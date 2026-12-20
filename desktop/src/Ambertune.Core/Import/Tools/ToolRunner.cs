using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Ambertune.Core.Import.Tools;

/// <summary>A helper program to run: its path, arguments (quoted as needed) and extra environment variables.</summary>
public sealed record ToolCommand(string FileName, IReadOnlyList<string> Arguments)
{
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    public override string ToString() => $"{Path.GetFileName(FileName)} {string.Join(' ', Arguments)}";
}

/// <summary>Runs helper programs (FFmpeg). Tests replace it with a fake.</summary>
public interface IToolRunner
{
    /// <summary>
    /// Runs the command and passes each line it prints (standard output and error) to the callbacks, on a background
    /// thread. Returns the exit code. Cancelling stops the program and everything it started, then throws
    /// <see cref="OperationCanceledException"/>. Throws <see cref="Win32Exception"/> if the program can't be started.
    /// </summary>
    Task<int> RunAsync(ToolCommand command, Action<string>? output, Action<string>? error, CancellationToken cancellationToken);
}

/// <summary>Runs helper programs as hidden processes with UTF-8 output.</summary>
public sealed class ProcessToolRunner : IToolRunner
{
    public async Task<int> RunAsync(ToolCommand command, Action<string>? output, Action<string>? error, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(command.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in command.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in command.Environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }

        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                output?.Invoke(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                error?.Invoke(e.Data);
            }
        };

        process.Start();
        ChildProcesses.Adopt(process);
        process.StandardInput.Close(); // nothing ever waits for typed input
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            throw;
        }

        return process.ExitCode;
    }

    private static void Stop(Process process)
    {
        try
        {
            // Stop anything the program started, too.
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }
}

/// <summary>
/// Ties helper programs to Ambertune's lifetime: they run in a Windows job object that closes when Ambertune exits, so
/// a download or conversion never keeps running in the background after Ambertune closed (or crashed).
/// </summary>
internal static class ChildProcesses
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;

    private static readonly Lazy<SafeFileHandle?> Job = new(Create);

    public static void Adopt(Process process)
    {
        try
        {
            if (Job.Value is { IsInvalid: false } job && !AssignProcessToJobObject(job, process.Handle))
            {
                Log.Warn($"Could not tie '{process.StartInfo.FileName}' to Ambertune (error {Marshal.GetLastPInvokeError()}).");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // It already exited.
        }
    }

    private static SafeFileHandle? Create()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            return null;
        }

        var info = new ExtendedLimitInformation { BasicLimitInformation = new BasicLimitInformation { LimitFlags = KillOnJobClose } };
        var size = Marshal.SizeOf<ExtendedLimitInformation>();
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, pointer, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, pointer, (uint)size))
            {
                Log.Warn($"Could not set up the job object for helper programs (error {Marshal.GetLastPInvokeError()}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }

        return job; // kept open for the life of the process; Windows closes it (and ends the helpers) when Ambertune exits
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
}

/// <summary>An <see cref="IProgress{T}"/> that calls back right away, on the reporting thread.</summary>
public sealed class ImmediateProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
