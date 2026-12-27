using System;
using CodeBrix.Audio.Engine.Abstracts;
using CodeBrix.Audio.Engine.Abstracts.Devices;
using CodeBrix.Audio.Engine.Structs;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>A sound engine whose device renders into memory when a test asks for it.</summary>
internal sealed class SilentEngine : AudioEngine
{
    public SilentDevice Device { get; private set; }

    public override AudioPlaybackDevice InitializePlaybackDevice(DeviceInfo? deviceInfo, AudioFormat format, DeviceConfig config = null) =>
        Device = new SilentDevice(this, format);

    public override AudioCaptureDevice InitializeCaptureDevice(DeviceInfo? deviceInfo, AudioFormat format, DeviceConfig config = null) =>
        throw new NotSupportedException();

    public override FullDuplexDevice InitializeFullDuplexDevice(
        DeviceInfo? playbackDeviceInfo, DeviceInfo? captureDeviceInfo, AudioFormat format, DeviceConfig config = null) =>
        throw new NotSupportedException();

    public override AudioCaptureDevice InitializeLoopbackDevice(AudioFormat format, DeviceConfig config = null) => throw new NotSupportedException();

    public override AudioPlaybackDevice SwitchDevice(AudioPlaybackDevice oldDevice, DeviceInfo newDeviceInfo, DeviceConfig config = null) =>
        throw new NotSupportedException();

    public override AudioCaptureDevice SwitchDevice(AudioCaptureDevice oldDevice, DeviceInfo newDeviceInfo, DeviceConfig config = null) =>
        throw new NotSupportedException();

    public override FullDuplexDevice SwitchDevice(
        FullDuplexDevice oldDevice, DeviceInfo? newPlaybackInfo, DeviceInfo? newCaptureInfo, DeviceConfig config = null) =>
        throw new NotSupportedException();

    public override void UpdateAudioDevicesInfo()
    {
    }

    protected override void CleanupBackend() => Device?.Dispose();

    /// <summary>The device of the engine.</summary>
    internal sealed class SilentDevice : AudioPlaybackDevice
    {
        public SilentDevice(AudioEngine engine, AudioFormat format)
            : base(engine, format, new NoSettings())
        {
        }

        public void Render(Span<float> samples) => RenderOutput(samples, Format.Channels);

        public override void Start() => IsRunning = true;

        public override void Stop() => IsRunning = false;

        public override void Dispose()
        {
            Stop();
            IsDisposed = true;
        }
    }

    private sealed class NoSettings : DeviceConfig
    {
    }
}
