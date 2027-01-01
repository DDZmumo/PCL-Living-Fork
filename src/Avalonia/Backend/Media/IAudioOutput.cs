// SPDX-License-Identifier: MPL-2.0
using NAudio.Wave;

namespace PCLLF.Desktop.Backend;

/// <summary>Creates a fresh device for one request and exposes its playback clock in frames.</summary>
public interface IAudioOutput
{
    IWavePlayer Open(out Func<long> position);
}
