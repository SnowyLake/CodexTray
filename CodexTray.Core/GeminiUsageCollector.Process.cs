using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CodexTray.Core;

public sealed partial class GeminiUsageCollector
{
    private readonly record struct CliImage(string Path, ulong Volume, Guid FileId, long Length, DateTime ModifiedUtc);

    private static string GetImagePath(SafeFileHandle file)
    {
        // An installer can retarget a PATH link while its old target is still open. Launch the path resolved by this handle.
        StringBuilder path = new(260);
        while (true)
        {
            uint length = GetFinalPathNameByHandleW(file, path, (uint)path.Capacity, 0);
            if (length == 0)
            {
                throw new Win32Exception();
            }
            if (length < path.Capacity)
            {
                return path.ToString();
            }
            path.EnsureCapacity(checked((int)length));
        }
    }

    private static CliImage? GetCliImage(string path, SafeFileHandle file)
    {
        // Some file systems cannot identify a replacement reliably. In that case recheck the version on every query.
        return GetFileInformationByHandleEx(file, 18 /* FileIdInfo */, out FileIdInformation id, (uint)Marshal.SizeOf<FileIdInformation>()) && id.FileId != Guid.Empty
            ? new CliImage(path, id.Volume, id.FileId, RandomAccess.GetLength(file), File.GetLastWriteTimeUtc(file))
            : null;
    }

    // All argument strings are fixed by the collector. CreateProcessW receives the absolute executable separately and never invokes a shell.
    private static async Task<(T Reply, int ExitCode)> RunCliAsync<T>(string executable, string arguments, Func<StreamWriter, StreamReader, StreamReader, Task<T>> exchange, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using SafeFileHandle job = CreateJobObjectW(0, 0);
        const uint limitActiveProcesses = 0x00000008, killOnJobClose = 0x00002000;
        JobExtendedLimitInformation limits = new() { Basic = new() { LimitFlags = limitActiveProcesses | killOnJobClose, ActiveProcessLimit = 1 } };
        if (job.IsInvalid || !SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref limits, Marshal.SizeOf<JobExtendedLimitInformation>()))
        {
            throw new Win32Exception();
        }

        using AnonymousPipeServerStream inputPipe = new(PipeDirection.Out);
        using AnonymousPipeServerStream outputPipe = new(PipeDirection.In);
        using AnonymousPipeServerStream errorPipe = new(PipeDirection.In);
        using StreamWriter input = new(inputPipe, new UTF8Encoding(false)) { AutoFlush = true };
        using StreamReader output = new(outputPipe, Encoding.UTF8);
        using StreamReader error = new(errorPipe, Encoding.UTF8);
        SafeProcessHandle process;
        lock (WindowsProcessStart.HandleInheritanceLock)
        {
            // Close all local copies before allowing an updater launch, including when CreateProcessW fails.
            using SafePipeHandle stdin = inputPipe.ClientSafePipeHandle;
            using SafePipeHandle stdout = outputPipe.ClientSafePipeHandle;
            using SafePipeHandle stderr = errorPipe.ClientSafePipeHandle;
            const uint inherit = 1;
            if (!SetHandleInformation(stdin, inherit, inherit) || !SetHandleInformation(stdout, inherit, inherit) || !SetHandleInformation(stderr, inherit, inherit))
            {
                throw new Win32Exception();
            }
            process = StartInJob(executable, arguments, job, stdin, stdout, stderr);
        }
        using SafeProcessHandle child = process;
        using CancellationTokenRegistration stop = token.Register(job.Dispose);
        T reply;
        try
        {
            reply = await exchange(input, output, error).ConfigureAwait(false);
        }
        catch
        {
            job.Dispose();
            token.ThrowIfCancellationRequested();
            throw;
        }
        finally
        {
            // At EOF the child normally already exited. Closing the job on timeout, cancellation or error also releases its pipes.
            WaitForSingleObject(child, uint.MaxValue);
        }
        if (!GetExitCodeProcess(child, out int exitCode))
        {
            throw new Win32Exception();
        }
        return (reply, exitCode);
    }

    private static SafeProcessHandle StartInJob(string executable, string arguments, SafeFileHandle job, SafePipeHandle input, SafePipeHandle output, SafePipeHandle error)
    {
        // WHY: Even print-mode /usage can start browser OAuth during startup. The job must be attached by CreateProcess itself.
        const int attributeCount = 2;
        nuint bytes = 0;
        InitializeProcThreadAttributeList(0, attributeCount, 0, ref bytes);
        if (bytes == 0)
        {
            throw new Win32Exception();
        }
        nint attributes = Marshal.AllocHGlobal(checked((nint)bytes + 4 * nint.Size));
        try
        {
            if (!InitializeProcThreadAttributeList(attributes, attributeCount, 0, ref bytes))
            {
                throw new Win32Exception();
            }
            try
            {
                nint jobHandle = attributes + (nint)bytes;
                nint pipes = jobHandle + nint.Size;
                Marshal.WriteIntPtr(jobHandle, job.DangerousGetHandle());
                Marshal.WriteIntPtr(pipes, input.DangerousGetHandle());
                Marshal.WriteIntPtr(pipes, nint.Size, output.DangerousGetHandle());
                Marshal.WriteIntPtr(pipes, 2 * nint.Size, error.DangerousGetHandle());
                const int jobList = 0x2000D, handleList = 0x20002;
                if (!UpdateProcThreadAttribute(attributes, 0, jobList, jobHandle, (nuint)nint.Size, 0, 0)
                    || !UpdateProcThreadAttribute(attributes, 0, handleList, pipes, (nuint)(3 * nint.Size), 0, 0))
                {
                    throw new Win32Exception();
                }

                StartupInfoEx startup = new()
                {
                    Size = Marshal.SizeOf<StartupInfoEx>(),
                    Flags = 0x100, // STARTF_USESTDHANDLES
                    Input = input.DangerousGetHandle(),
                    Output = output.DangerousGetHandle(),
                    Error = error.DangerousGetHandle(),
                    Attributes = attributes,
                };
                var environment = new ProcessStartInfo().Environment;
                environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
                string block = string.Join('\0', environment.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => $"{pair.Key}={pair.Value}")) + "\0\0";
                const uint noWindow = 0x08000000, extendedStartupInfo = 0x00080000, unicodeEnvironment = 0x00000400;
                if (!CreateProcessW(executable, new StringBuilder($"\"{executable}\" {arguments}"), 0, 0, true, noWindow | extendedStartupInfo | unicodeEnvironment,
                                    block, Path.GetDirectoryName(executable), ref startup, out ProcessInformation process))
                {
                    throw new Win32Exception();
                }
                using SafeWaitHandle thread = new(process.Thread, ownsHandle: true);
                return new SafeProcessHandle(process.Process, ownsHandle: true);
            }
            finally
            {
                DeleteProcThreadAttributeList(attributes);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(attributes);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInformation
    {
        public ulong Volume;
        public Guid FileId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, ReservedSize;
        public nint ReservedBuffer, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimitInformation
    {
        public JobBasicLimitInformation Basic;
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimitInformation
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, nint name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref JobExtendedLimitInformation information, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(SafePipeHandle handle, uint mask, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nuint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value, nuint size, nint previous, nint returnedSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint list);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string executable, StringBuilder command, nint processAttributes, nint threadAttributes, bool inheritHandles, uint flags,
                                              string environment, string? directory, ref StartupInfoEx startup, out ProcessInformation process);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int exitCode);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, out FileIdInformation info, uint size);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);
}
