// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using PCLLF.Desktop.Backend;

namespace PCLLF.Host.Linux;

internal static class LinuxAudio
{
    internal static IAudioOutput? Create()
    {
        if (!Available(SdlQueue.Library)) return null;
        bool extra = Available(SoundFile.Library);
        return new QueuedAudioOutput(extra
            ? "SDL2 输出 · WAV、Ogg Vorbis，其他格式（MP3、FLAC、Opus 等）取决于系统 libsndfile。"
            : "SDL2 输出 · WAV、Ogg Vorbis。更多格式需安装 libsndfile 或使用系统播放器。",
            (rate, channels) => new SdlQueue(rate, channels), extra ? path => new SoundFile(path) : null);
    }

    private static bool Available(string library)
    {
        if (!NativeLibrary.TryLoad(library, out var handle)) return false;
        NativeLibrary.Free(handle);
        return true;
    }

    private sealed class SdlQueue : IPcmQueue
    {
        internal const string Library = "libSDL2-2.0.so.0";
        private const uint Audio = 0x10;
        private readonly int frameBytes;
        private uint device;

        [StructLayout(LayoutKind.Sequential)]
        private struct Spec
        {
            internal int Rate;
            internal ushort Format;
            internal byte Channels, Silence;
            internal ushort Samples, Padding;
            internal uint Size;
            internal nint Callback, UserData;
        }

        internal SdlQueue(int rate, int channels)
        {
            frameBytes = sizeof(float) * channels;
            var spec = new Spec { Rate = rate, Format = 0x8120, Channels = (byte)channels, Samples = 1024 };
            if (SDL_InitSubSystem(Audio) != 0) throw new IOException("无法初始化 SDL2 音频。");
            try
            {
                device = SDL_OpenAudioDevice(0, 0, in spec, 0, 0);
                if (device == 0) throw new IOException("SDL2 未能打开默认音频设备。");
            }
            catch { SDL_QuitSubSystem(Audio); throw; }
        }

        public int QueuedFrames => checked((int)SDL_GetQueuedAudioSize(device)) / frameBytes;
        public void SetPaused(bool paused) => SDL_PauseAudioDevice(device, paused ? 1 : 0);
        public void Clear()
        {
            SetPaused(true);
            SDL_ClearQueuedAudio(device);
        }

        public void Enqueue(float[] samples, int frames)
        {
            if (SDL_QueueAudio(device, samples, checked((uint)(frames * frameBytes))) != 0)
                throw new IOException("SDL2 音频输出失败。");
        }

        public void Dispose()
        {
            if (device == 0) return;
            SDL_CloseAudioDevice(device);
            device = 0;
            SDL_QuitSubSystem(Audio);
        }

        [DllImport(Library)] private static extern int SDL_InitSubSystem(uint flags);
        [DllImport(Library)] private static extern void SDL_QuitSubSystem(uint flags);
        [DllImport(Library)] private static extern uint SDL_OpenAudioDevice(nint name, int capture, in Spec desired, nint actual, int changes);
        [DllImport(Library)] private static extern void SDL_CloseAudioDevice(uint device);
        [DllImport(Library)] private static extern void SDL_PauseAudioDevice(uint device, int pause);
        [DllImport(Library)] private static extern uint SDL_GetQueuedAudioSize(uint device);
        [DllImport(Library)] private static extern int SDL_QueueAudio(uint device, [In] float[] samples, uint bytes);
        [DllImport(Library)] private static extern void SDL_ClearQueuedAudio(uint device);
    }

    private sealed class SoundFile : IPcmDecoder
    {
        internal const string Library = "libsndfile.so.1";
        [StructLayout(LayoutKind.Sequential)]
        private struct Info
        {
            internal long Frames;
            internal int Rate, Channels, Format, Sections, Seekable;
        }
        private nint file;
        private readonly Info info;
        internal SoundFile(string path)
        {
            file = sf_open(path, 0x10, out info);
            if (file == 0) throw new IOException("系统 libsndfile 无法解码该文件，请尝试系统播放器。");
        }
        public int Channels => info.Channels;
        public int SampleRate => info.Rate;
        public long Frames => info.Frames;
        public int Read(float[] samples, int frames) => checked((int)sf_readf_float(file, samples, frames));
        public long Seek(long frame) => sf_seek(file, frame, 0);
        public void Dispose()
        {
            if (file != 0) sf_close(file);
            file = 0;
        }

        [DllImport(Library)] private static extern nint sf_open(string path, int mode, out Info info);
        [DllImport(Library)] private static extern int sf_close(nint file);
        [DllImport(Library)] private static extern long sf_readf_float(nint file, [Out] float[] samples, long frames);
        [DllImport(Library)] private static extern long sf_seek(nint file, long frames, int origin);
    }
}
