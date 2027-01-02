// SPDX-License-Identifier: MPL-2.0
using NAudio.Wave;
using PCLLF.Desktop.Backend;

namespace PCLLF.Host.Windows;

internal sealed class WindowsAudioOutput : IWaveAudioOutput
{
    public IWavePlayer Open(out Func<long> position)
    {
        var device = new WaveOutEvent { DeviceNumber = -1, DesiredLatency = 160 };
        position = () => device.GetPosition() / Math.Max(1, device.OutputWaveFormat.BlockAlign);
        return device;
    }
}
