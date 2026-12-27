using System;
using CodeBrix.VideoPlayback.Streaming.Timing;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Timing;

/// <summary>Every time here is made up, so nothing depends on how fast the computer is.</summary>
public class LiveClockTests
{
    private const double Start = 5000;

    [Fact]
    public void Playback_begins_a_buffer_time_after_the_first_packet()
    {
        //Arrange
        Simulation network = new Simulation(300);

        //Act
        network.Run(0, 290);
        bool waitsBefore = network.Clock.IsWaiting(Ms(Start + 290));
        network.Run(290, 340);

        //Assert
        waitsBefore.Should().BeTrue();
        network.Clock.IsWaiting(Ms(Start + 340)).Should().BeFalse();
        network.Position.Should().BeApproximately(40, 1);
    }

    [Fact]
    public void In_a_steady_network_playback_keeps_the_buffer_time()
    {
        //Arrange
        Simulation network = new Simulation(300);

        //Act
        network.Run(0, 60_000);

        //Assert
        network.Delay.Should().BeApproximately(300, 2);
        network.Clock.Stalls.Should().Be(0);
        network.Clock.GetBuffered(Ms(Start + 60_000)).TotalMilliseconds.Should().BeInRange(255, 302);
    }

    [Fact]
    public void A_burst_at_the_beginning_does_not_become_delay()
    {
        //Arrange - the server first sends the last two seconds at once
        Simulation network = new Simulation(300) { Burst = 2000 };

        //Act
        network.Run(0, 1000);

        //Assert
        network.Position.Should().BeApproximately(1000 + 2000 - 300, 45);
    }

    [Fact]
    public void Uneven_arrival_within_the_buffer_time_does_not_stop_playback()
    {
        //Arrange
        Random random = new Random(1);
        Simulation network = new Simulation(300) { Lag = _ => random.Next(0, 250) };

        //Act
        network.Run(0, 60_000);

        //Assert
        network.Clock.Stalls.Should().Be(0);
        network.LongestStep.Should().BeLessThan(12);
    }

    [Fact]
    public void After_a_short_stall_playback_catches_up_without_a_jump()
    {
        //Arrange - from 10 s on nothing comes for 900 ms, and then all of it
        Simulation network = new Simulation(300) { Lag = time => time is >= 10_000 and < 10_900 ? 10_900 - time : 0 };

        //Act
        network.Run(0, 11_200);
        double delayAfterStall = network.Delay;
        network.Run(11_200, 90_000);

        //Assert
        network.Clock.Stalls.Should().Be(1);
        delayAfterStall.Should().BeGreaterThan(700);
        network.LongestStep.Should().BeLessThan(11);
        network.Delay.Should().BeApproximately(300, 65);
    }

    [Fact]
    public void After_a_long_stall_playback_jumps_to_the_live_point()
    {
        //Arrange
        Simulation network = new Simulation(300) { Lag = time => time is >= 10_000 and < 14_000 ? 14_000 - time : 0 };

        //Act
        network.Run(0, 14_500);

        //Assert
        network.LongestStep.Should().BeGreaterThan(2000);
        network.Delay.Should().BeLessThan(700);
    }

    [Fact]
    public void A_way_that_has_become_longer_for_good_gets_its_buffer_again()
    {
        //Arrange
        Simulation network = new Simulation(300) { Lag = time => time >= 20_000 ? 500 : 0 };

        //Act
        network.Run(0, 90_000);

        //Assert
        network.Clock.Stalls.Should().Be(1);
        network.Delay.Should().BeApproximately(300, 65);
        network.Clock.GetBuffered(Ms(Start + 90_000)).TotalMilliseconds.Should().BeInRange(200, 370);
    }

    [Fact]
    public void A_sender_with_a_faster_clock_is_followed()
    {
        //Arrange - half a percent is far more than real clocks differ
        Simulation network = new Simulation(300) { SenderSpeed = 1.005 };

        //Act
        network.Run(0, 300_000);

        //Assert
        network.Clock.Stalls.Should().Be(0);
        network.Delay.Should().BeInRange(230, 420);
        network.LongestStep.Should().BeLessThan(11);
    }

    [Fact]
    public void Pictures_that_come_seldom_are_no_stall()
    {
        //Arrange
        Simulation network = new Simulation(300) { Interval = 1000 };

        //Act
        network.Run(0, 60_000);

        //Assert
        network.Clock.Stalls.Should().Be(0);
        network.Delay.Should().BeApproximately(300, 5);
    }

    [Fact]
    public void A_new_connection_goes_on_after_the_rest_of_the_old_one()
    {
        //Arrange
        Simulation network = new Simulation(300);
        network.Run(0, 10_000);
        double end = network.Position + 300;

        //Act - nothing comes for two seconds; then there is a connection whose clock shows something else
        network.RunWithoutPackets(10_000, 12_000);
        double afterDrain = network.Position;
        network.Clock.Begin();
        network.MediaStart = 777_777;
        network.Run(12_000, 20_000);

        //Assert
        afterDrain.Should().BeApproximately(end, 45);
        network.Position.Should().BeApproximately(20_000 - 300, 5);
        network.Clock.Stalls.Should().Be(0);
    }

    [Fact]
    public void The_sound_device_leads_while_it_plays()
    {
        //Arrange - it runs a little slower than the computer's clock
        Simulation network = new Simulation(300);
        network.Run(0, 1000);
        double sound = network.Position;

        //Act
        for (double now = 1000; now < 11_000; now += 10)
        {
            network.Run(now, now + 10);
            sound += 9.99;
            network.Clock.SoundPlayed(Ms(sound), Ms(Start + now + 10));
        }

        //Assert
        network.Position.Should().BeApproximately(sound, 1);
        network.Clock.Correction.Should().Be(0);
    }

    [Fact]
    public void Correction_asks_the_sound_to_hurry_when_it_is_behind()
    {
        //Arrange
        Simulation network = new Simulation(300) { Lag = time => time is >= 10_000 and < 10_900 ? 10_900 - time : 0 };

        //Act
        network.Run(0, 11_500);

        //Assert
        network.Clock.Correction.Should().Be(1);
    }

    [Fact]
    public void A_sender_that_sets_its_clock_is_followed()
    {
        //Arrange
        Simulation network = new Simulation(300);
        network.Run(0, 5000);

        //Act
        network.MediaStart = 3_600_000;
        network.Run(5000, 10_000);

        //Assert
        network.Position.Should().BeApproximately(10_000 - 300, 45);
    }

    [Fact]
    public void Times_may_be_negative()
    {
        //Arrange
        Simulation network = new Simulation(300) { MediaStart = -400 };

        //Act
        network.Run(0, 10_000);

        //Assert
        network.Position.Should().BeApproximately(10_000 - 300, 5);
        network.Clock.Stalls.Should().Be(0);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(1000)]
    public void A_track_that_is_moved_back_gets_its_buffer_again_at_once(double distance)
    {
        //Arrange - the sender's first report shows that everything is older than its arrival made believe
        Simulation network = new Simulation(300);
        network.Run(0, 1000);

        //Act
        network.MediaStart -= distance;
        network.Run(1000, 1000 + distance + 100);

        //Assert - it stood still for that long, and never went back
        network.Position.Should().BeApproximately(1100 - 300, 45);
        network.Delay.Should().BeApproximately(300, 45);
        network.Clock.IsWaiting(Ms(Start + 1000 + distance + 100)).Should().BeFalse();
        network.Clock.Stalls.Should().Be(0);
        network.ShortestStep.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void A_track_that_is_moved_back_before_playback_begins_costs_nothing()
    {
        //Arrange
        Simulation network = new Simulation(300);
        network.Run(0, 100);

        //Act
        network.MediaStart -= 500;
        network.Run(100, 2000);

        //Assert
        network.Position.Should().BeApproximately(2000 - 500 - 300, 45);
        network.Delay.Should().BeApproximately(300, 45);
    }

    private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    /// <summary>A sender, a network and a player that looks every 10 ms.</summary>
    private sealed class Simulation
    {
        private double nextPacket;

        public Simulation(double bufferTime)
        {
            Clock = new LiveClock(Ms(bufferTime), TimeSpan.FromSeconds(2));
        }

        public LiveClock Clock { get; }

        /// <summary>How much later than usual a packet of a certain time arrives.</summary>
        public Func<double, double> Lag { get; set; } = _ => 0;

        public double Burst { get; set; }

        public double Interval { get; set; } = 40;

        public double SenderSpeed { get; set; } = 1;

        public double MediaStart { get; set; } = 12_345;

        public double Position { get; private set; }

        public double Delay { get; private set; }

        /// <summary>The most playback has gone forward within 10 ms.</summary>
        public double LongestStep { get; private set; }

        public double ShortestStep { get; private set; }

        public void Run(double from, double to) => Run(from, to, true);

        public void RunWithoutPackets(double from, double to)
        {
            Run(from, to, false);
            nextPacket = to;
        }

        private void Run(double from, double to, bool sends)
        {
            double latest = from;
            for (double now = from; now < to; now += 10)
            {
                while (sends && nextPacket - Burst <= now)
                {
                    // Packets stay in order, as in a TCP connection.
                    double arrival = Math.Max(Math.Max(nextPacket - Burst, 0) + Lag(nextPacket), latest);
                    if (arrival >= now + 10) break;
                    latest = arrival;
                    Clock.Received(true, Ms(MediaStart + (nextPacket * SenderSpeed)), Ms(Start + arrival));
                    nextPacket += Interval;
                }

                double before = Position;
                Position = Clock.GetPosition(Ms(Start + now + 10)).TotalMilliseconds;
                Delay = Clock.GetDelay(Ms(Start + now + 10)).TotalMilliseconds;
                if (now <= 400) continue;
                LongestStep = Math.Max(LongestStep, Position - before);
                ShortestStep = Math.Min(ShortestStep, Position - before);
            }
        }
    }
}
