using System;

namespace CodeBrix.VideoPlayback.Streaming.Timing;

/// <summary>
/// Says which moment of the stream should be seen and heard now, and keeps that moment close behind the live point.
/// </summary>
/// <remarks>
/// <para>
/// Playback time runs through all connections of a session: it is zero at the very first packet, and the first packet of a
/// later connection gets the time that has passed since then. So nothing behind this class has to know about connections.
/// </para>
/// <para>
/// The clock aims at a fixed distance behind the arrival of the media, the buffer time. When it is too far from there it
/// corrects by playing five percent faster or slower; when it is hopelessly late it jumps; and when nothing has come to be
/// played it stands still instead of running away from the stream. It also stands still when the sender corrects the times
/// of a track to earlier ones, until the live point is far enough ahead again. While there is sound, the sound device
/// leads: it is what people hear, and its speed differs a little from that of the computer's clock. The sound then also
/// does the correcting, as <see cref="Correction" /> tells it.
/// </para>
/// <para>All times of the computer's clock are given in, so the class has no clock itself. It can be used from any thread.</para>
/// </remarks>
internal sealed class LiveClock
{
    private const double CorrectionSpeed = 0.05;
    private const double FollowSound = 0.1;

    /// <summary>How much the added delay shrinks again in a second without trouble.</summary>
    private const double CautionDecay = 0.01;

    private static readonly TimeSpan StartCorrecting = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan StopCorrecting = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan SoundLeads = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TrackIsSilent = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan NoticeableStall = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan Nonsense = TimeSpan.FromMinutes(1);

    private readonly object sync = new object();
    private readonly TimeSpan bufferTime;
    private readonly TimeSpan maxDelay;
    private readonly ArrivalTracker video = new ArrivalTracker();
    private readonly ArrivalTracker audio = new ArrivalTracker();

    private TimeSpan position;
    private TimeSpan lastUpdate;
    private TimeSpan end;
    private int correction;
    private long stalls;

    private bool hasOrigin;
    private TimeSpan origin;
    private bool needsBase;
    private TimeSpan mediaBase;

    private bool isSettling;
    private TimeSpan settleFrom;
    private TimeSpan firstTime;
    private TimeSpan drainEnd = TimeSpan.MinValue;

    private bool isRealigning;
    private bool isHolding;
    private TimeSpan holdStart;
    private TimeSpan? dataAfterHold;
    private TimeSpan caution;
    private TimeSpan soundLeadsUntil = TimeSpan.MinValue;

    public LiveClock(TimeSpan bufferTime, TimeSpan maxDelay)
    {
        this.bufferTime = bufferTime;
        this.maxDelay = maxDelay;
        needsBase = true;
    }

    /// <summary>How often playback had to stand still although the connection was there.</summary>
    public long Stalls
    {
        get
        {
            lock (sync) return stalls;
        }
    }

    /// <summary>The delay that is aimed at.</summary>
    public TimeSpan TargetDelay
    {
        get
        {
            lock (sync) return bufferTime + caution;
        }
    }

    /// <summary>A new connection is about to deliver. What is left of the old one is still played to its end.</summary>
    public void Begin()
    {
        lock (sync) BeginCore();
    }

    /// <summary>Notes that a packet has come.</summary>
    /// <param name="isVideo">Which track it belongs to.</param>
    /// <param name="mediaTime">Its time on the sender's clock.</param>
    /// <param name="now">The time on this computer's clock.</param>
    /// <returns>Its playback time.</returns>
    public TimeSpan Received(bool isVideo, TimeSpan mediaTime, TimeSpan now)
    {
        lock (sync)
        {
            if (!hasOrigin)
            {
                hasOrigin = true;
                origin = now;
                lastUpdate = TimeSpan.Zero;
            }

            now -= origin;
            Advance(now);

            // A sender that sets its clock while it sends is treated like a new connection.
            if (!needsBase && (mediaTime + mediaBase - now).Duration() > Nonsense + maxDelay) BeginCore();
            bool isFirst = needsBase;
            if (needsBase)
            {
                needsBase = false;
                mediaBase = now - mediaTime;
                firstTime = now;
                settleFrom = now;
                isSettling = true;
                isHolding = false;
            }

            TimeSpan time = mediaTime + mediaBase;
            if ((isVideo ? video : audio).Add(time, now))
            {
                end = !audio.HasData || (video.HasData && video.End > audio.End) ? video.End : audio.End;
                isRealigning = !isSettling && position - Target(now) > StartCorrecting;
            }

            if (isFirst || time > end) end = time;
            if (time < firstTime) firstTime = time;
            if (isHolding) dataAfterHold ??= now;
            return time;
        }
    }

    /// <summary>The playback time that should be seen and heard now.</summary>
    public TimeSpan GetPosition(TimeSpan now)
    {
        lock (sync)
        {
            Advance(now - origin);
            return position;
        }
    }

    /// <summary>Whether playback is standing still, or has not begun: nothing new may be shown or heard.</summary>
    public bool IsWaiting(TimeSpan now)
    {
        lock (sync)
        {
            Advance(now - origin);
            return isHolding || isRealigning || !HasData || (isSettling && position >= drainEnd);
        }
    }

    /// <summary>1 when the sound should be shortened to catch up, -1 when it should be stretched, otherwise 0.</summary>
    public int Correction
    {
        get
        {
            lock (sync) return isHolding || isRealigning || isSettling ? 0 : correction;
        }
    }

    /// <summary>Tells which moment of the sound is being handed to the sound device now.</summary>
    public void SoundPlayed(TimeSpan time, TimeSpan now)
    {
        lock (sync)
        {
            now -= origin;
            Advance(now);
            if (isHolding || isRealigning || isSettling) return;
            position += (time - position) * FollowSound;
            soundLeadsUntil = now + SoundLeads;
        }
    }

    /// <summary>How much of the stream is there and has not been played.</summary>
    public TimeSpan GetBuffered(TimeSpan now)
    {
        lock (sync)
        {
            Advance(now - origin);
            return HasData && end > position ? end - position : TimeSpan.Zero;
        }
    }

    /// <summary>How long after its arrival the stream is being played.</summary>
    public TimeSpan GetDelay(TimeSpan now)
    {
        lock (sync)
        {
            now -= origin;
            Advance(now);
            TimeSpan delay = HasData ? now - Offset() - position : TimeSpan.Zero;
            return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
        }
    }

    private bool HasData => video.HasData || audio.HasData;

    private void BeginCore()
    {
        needsBase = true;
        if (HasData) drainEnd = end;
        video.Reset();
        audio.Reset();
        correction = 0;
        isHolding = false;
        isRealigning = false;
        soundLeadsUntil = TimeSpan.MinValue;
    }

    private void Advance(TimeSpan now)
    {
        TimeSpan passed = now - lastUpdate;
        if (passed <= TimeSpan.Zero && !isSettling) return;
        if (passed < TimeSpan.Zero) passed = TimeSpan.Zero;
        lastUpdate = now > lastUpdate ? now : lastUpdate;

        if (!HasData || isSettling)
        {
            // What the previous connection has left is played first, in peace.
            if (position < drainEnd) position = Min(position + passed, drainEnd);
            if (!HasData || position < drainEnd) return;
        }

        TimeSpan target = Target(now);
        if (isSettling)
        {
            // Nothing is visible yet, so it can go where it should be at once. Servers may send the last seconds in one go
            // first; waiting for the buffer time shows where the live point really is.
            position = target > drainEnd ? target : drainEnd;
            if (position >= firstTime && now >= settleFrom + bufferTime) isSettling = false;
            return;
        }

        if (isRealigning)
        {
            // Going back is impossible, and slowing down would take many seconds with the sound out of step or left out.
            if (target < position) return;
            isRealigning = false;
            passed = Min(passed, target - position);
        }

        if (isHolding && !TryResume(now)) return;
        bool soundLeads = now < soundLeadsUntil;
        TimeSpan next = position + (soundLeads ? passed : passed * (1 + (correction * CorrectionSpeed)));
        TimeSpan limit = LastMoment();
        if (next >= limit)
        {
            if (limit > position) position = limit;
            isHolding = true;
            holdStart = now;
            dataAfterHold = null;
            correction = 0;
            return;
        }

        position = next;
        caution -= passed * CautionDecay;
        if (caution < TimeSpan.Zero) caution = TimeSpan.Zero;
        if (target - position > maxDelay - bufferTime - caution && end >= target)
        {
            position = target;
            correction = 0;
            return;
        }

        ChooseCorrection(target);
    }

    /// <summary>After a stall, plays on when there is a buffer again, or when it has had time to grow.</summary>
    private bool TryResume(TimeSpan now)
    {
        if (dataAfterHold == null) return false;
        if (end - position < bufferTime && now - dataAfterHold.Value < bufferTime) return false;

        isHolding = false;
        if (now - holdStart < NoticeableStall) return true;
        stalls++;

        // The same network will do it again, so a little more is kept ready for a while.
        TimeSpan most = Min((maxDelay - bufferTime) / 2, TimeSpan.FromSeconds(1));
        caution = Min(caution + Min(now - holdStart, bufferTime / 2), most);
        return true;
    }

    private void ChooseCorrection(TimeSpan target)
    {
        TimeSpan behind = target - position;

        // When the way through the network has become longer, there is nothing to catch up with: it would only empty the buffer.
        if (behind > TimeSpan.Zero) behind = Min(behind, FirstToEnd() - position - bufferTime);
        if (correction == 0) correction = behind > StartCorrecting ? 1 : behind < -StartCorrecting ? -1 : 0;
        else if (correction > 0 ? behind < StopCorrecting : behind > -StopCorrecting) correction = 0;
    }

    /// <summary>A track that has fallen silent no longer says anything about the network.</summary>
    private bool Counts(ArrivalTracker track) => track.HasData && track.End >= end - TrackIsSilent;

    private TimeSpan Offset()
    {
        if (!Counts(video)) return audio.Offset;
        if (!Counts(audio)) return video.Offset;
        return video.Offset > audio.Offset ? video.Offset : audio.Offset;
    }

    /// <summary>Where playback should be: the buffer time behind the live point.</summary>
    private TimeSpan Target(TimeSpan now) => now - Offset() - bufferTime - caution;

    /// <summary>The moment up to which playback can go without missing something: when the next packet is due.</summary>
    private TimeSpan LastMoment()
    {
        TimeSpan videoEnd = video.HasData ? NextAfter(video) : TimeSpan.MinValue;
        TimeSpan audioEnd = audio.HasData ? NextAfter(audio) : TimeSpan.MinValue;
        return videoEnd > audioEnd ? videoEnd : audioEnd;
    }

    /// <summary>When the next packet of a track is due. After a single one, nobody knows; it may be a slow stream.</summary>
    private static TimeSpan NextAfter(ArrivalTracker track) =>
        track.End + (track.Interval == TimeSpan.Zero ? LongestWait : Min(track.Interval, LongestWait));

    private TimeSpan FirstToEnd()
    {
        TimeSpan videoEnd = Counts(video) ? video.End + video.Interval : TimeSpan.MaxValue;
        TimeSpan audioEnd = Counts(audio) ? audio.End + audio.Interval : TimeSpan.MaxValue;
        return Min(videoEnd, audioEnd);
    }

    private static TimeSpan Min(TimeSpan first, TimeSpan second) => first < second ? first : second;
}
