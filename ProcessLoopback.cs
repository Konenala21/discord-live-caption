// WASAPI process loopback: capture the audio of one process tree only.
// Targets C# 5 so the compiler shipped with Windows can build it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace VoiceSubtitle
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormat
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SampleRate;
        public uint AverageBytesPerSecond;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ActivationParams
    {
        public int ActivationType;
        public uint TargetProcessId;
        public int ProcessLoopbackMode;
    }

    // PROPVARIANT holding a VT_BLOB, x64 layout.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct BlobPropVariant
    {
        [FieldOffset(0)] public ushort VariantType;
        [FieldOffset(8)] public uint BlobSize;
        [FieldOffset(16)] public IntPtr BlobData;
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgileObject { }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object activated);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        void Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, ref WaveFormat format, IntPtr sessionGuid);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported(int shareMode, ref WaveFormat format, out IntPtr closestMatch);
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);
        void GetService([MarshalAs(UnmanagedType.LPStruct)] Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }

    class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEvent Done = new ManualResetEvent(false);

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            Done.Set();
        }
    }

    static class ProcessTree
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ProcessEntry
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public IntPtr DefaultHeapId;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int BasePriority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
        static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
        static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        // Accepts an exe name or a PID. Returns 0 when nothing is running.
        public static uint Resolve(string target)
        {
            uint processId;
            if (uint.TryParse(target, out processId)) return IsRunning(processId) ? processId : 0;
            return FindRoot(target);
        }

        public static bool IsRunning(uint processId)
        {
            try
            {
                using (var process = Process.GetProcessById((int)processId)) return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        // Returns the top-most process with this exe name that has the most same-named children, or 0.
        static uint FindRoot(string exeName)
        {
            var parents = new Dictionary<uint, uint>();
            IntPtr snapshot = CreateToolhelp32Snapshot(0x2, 0);
            var entry = new ProcessEntry();
            entry.Size = (uint)Marshal.SizeOf(typeof(ProcessEntry));
            for (bool more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
            {
                if (string.Equals(entry.ExeFile, exeName, StringComparison.OrdinalIgnoreCase))
                {
                    parents[entry.ProcessId] = entry.ParentProcessId;
                }
            }
            CloseHandle(snapshot);

            uint best = 0;
            int bestChildren = -1;
            foreach (var pair in parents)
            {
                if (parents.ContainsKey(pair.Value)) continue;
                int children = 0;
                foreach (uint parent in parents.Values)
                {
                    if (parent == pair.Key) children++;
                }
                if (children > bestChildren)
                {
                    best = pair.Key;
                    bestChildren = children;
                }
            }
            return best;
        }
    }

    static class ProcessLoopback
    {
        public const int SampleRate = 48000;
        public const int Channels = 2;
        public const int BytesPerFrame = Channels * 2;

        const uint StreamFlagsLoopback = 0x00020000;
        const uint StreamFlagsEventCallback = 0x00040000;
        const uint BufferFlagsSilent = 0x2;

        [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
        static extern void ActivateAudioInterfaceAsync(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            [MarshalAs(UnmanagedType.LPStruct)] Guid interfaceId,
            IntPtr activationParams,
            IActivateAudioInterfaceCompletionHandler handler,
            out IActivateAudioInterfaceAsyncOperation operation);

        // Feeds 16-bit stereo PCM to onAudio until it returns false or the process exits.
        // Must be called from an MTA thread.
        public static void Capture(uint processId, Func<byte[], bool> onAudio)
        {
            IAudioClient client = Activate(processId);

            var format = new WaveFormat();
            format.FormatTag = 1; // PCM
            format.Channels = Channels;
            format.SampleRate = SampleRate;
            format.BitsPerSample = 16;
            format.BlockAlign = BytesPerFrame;
            format.AverageBytesPerSecond = SampleRate * BytesPerFrame;

            client.Initialize(0, StreamFlagsLoopback | StreamFlagsEventCallback, 2000000, 0, ref format, IntPtr.Zero);
            var packetReady = new AutoResetEvent(false);
            client.SetEventHandle(packetReady.SafeWaitHandle.DangerousGetHandle());

            object service;
            client.GetService(typeof(IAudioCaptureClient).GUID, out service);
            var capture = (IAudioCaptureClient)service;

            var sinceAliveCheck = Stopwatch.StartNew();
            bool running = true;
            client.Start();
            try
            {
                while (running)
                {
                    packetReady.WaitOne(100);
                    uint packetFrames;
                    for (capture.GetNextPacketSize(out packetFrames); running && packetFrames > 0; capture.GetNextPacketSize(out packetFrames))
                    {
                        IntPtr data;
                        uint frames, flags;
                        ulong devicePosition, qpcPosition;
                        capture.GetBuffer(out data, out frames, out flags, out devicePosition, out qpcPosition);
                        var chunk = new byte[frames * BytesPerFrame];
                        if ((flags & BufferFlagsSilent) == 0) Marshal.Copy(data, chunk, 0, chunk.Length);
                        capture.ReleaseBuffer(frames);
                        running = onAudio(chunk);
                    }
                    if (sinceAliveCheck.ElapsedMilliseconds > 1000)
                    {
                        sinceAliveCheck.Restart();
                        running = running && ProcessTree.IsRunning(processId);
                    }
                }
            }
            finally
            {
                client.Stop();
                Marshal.ReleaseComObject(capture);
                Marshal.ReleaseComObject(client);
                packetReady.Dispose();
                // Activation leaves hidden COM references behind. Until they are collected,
                // the next capture of this process fails in Initialize with E_UNEXPECTED.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
        }

        static IAudioClient Activate(uint processId)
        {
            var parameters = new ActivationParams();
            parameters.ActivationType = 1; // process loopback
            parameters.TargetProcessId = processId;
            parameters.ProcessLoopbackMode = 0; // include target process tree

            IntPtr parametersPointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(ActivationParams)));
            Marshal.StructureToPtr(parameters, parametersPointer, false);

            var variant = new BlobPropVariant();
            variant.VariantType = 65; // VT_BLOB
            variant.BlobSize = (uint)Marshal.SizeOf(typeof(ActivationParams));
            variant.BlobData = parametersPointer;
            IntPtr variantPointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(BlobPropVariant)));
            Marshal.StructureToPtr(variant, variantPointer, false);

            try
            {
                var handler = new ActivationHandler();
                IActivateAudioInterfaceAsyncOperation operation;
                ActivateAudioInterfaceAsync("VAD\\Process_Loopback", typeof(IAudioClient).GUID, variantPointer, handler, out operation);
                if (!handler.Done.WaitOne(5000)) throw new TimeoutException("Audio activation timed out");

                int result;
                object activated;
                operation.GetActivateResult(out result, out activated);
                Marshal.ReleaseComObject(operation);
                Marshal.ThrowExceptionForHR(result);
                return (IAudioClient)activated;
            }
            finally
            {
                Marshal.FreeHGlobal(variantPointer);
                Marshal.FreeHGlobal(parametersPointer);
            }
        }
    }
}
