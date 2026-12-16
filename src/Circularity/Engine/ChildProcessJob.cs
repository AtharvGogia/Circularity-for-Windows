using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Circularity.Engine;

/// <summary>
/// A Windows Job Object with <c>KILL_ON_JOB_CLOSE</c>, so child processes (and any grandchildren they
/// spawn, such as <c>soffice.com</c> → <c>soffice.exe</c> → <c>soffice.bin</c>) are automatically
/// terminated if Circularity crashes or when this job is disposed.
/// </summary>
internal sealed class ChildProcessJob : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    private static readonly Lazy<ChildProcessJob?> Shared = new(TryCreate);

    private IntPtr _handle;

    private ChildProcessJob(IntPtr handle) => _handle = handle;

    /// <summary>
    /// Creates a new job object configured to kill all assigned processes when closed.
    /// Returns null (and logs) if Windows refuses to create or configure it.
    /// </summary>
    public static ChildProcessJob? TryCreate()
    {
        IntPtr handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
        {
            Log.Write($"Couldn't create child process job (error {Marshal.GetLastWin32Error()}).");
            return null;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JobObjectLimitKillOnJobClose,
            },
        };
        uint length = (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ref info, length))
        {
            int error = Marshal.GetLastWin32Error();
            CloseHandle(handle);
            Log.Write($"Couldn't configure child process job (error {error}).");
            return null;
        }

        return new ChildProcessJob(handle);
    }

    /// <summary>
    /// Assigns <paramref name="process"/> to a process-wide job object so it never outlives Circularity.
    /// Failure is logged and ignored so conversions aren't blocked by job restrictions.
    /// </summary>
    public static void Attach(Process process) => Shared.Value?.TryAssign(process);

    /// <summary>Assigns <paramref name="process"/> to this job object. Failure is logged and ignored.</summary>
    public bool TryAssign(Process process)
    {
        if (_handle == IntPtr.Zero)
            return false;
        try
        {
            if (AssignProcessToJobObject(_handle, process.Handle))
                return true;
            int error = Marshal.GetLastWin32Error();
            // A short-lived process can exit before we assign it; that isn't worth logging.
            if (!process.HasExited)
                Log.Write($"Couldn't assign process {process.Id} to job object (error {error}).");
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        IntPtr handle = System.Threading.Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
            CloseHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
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
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        int jobObjectInformationClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInformation,
        uint cbJobObjectInformationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
