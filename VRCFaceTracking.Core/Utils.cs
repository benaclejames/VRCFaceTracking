using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;

namespace VRCFaceTracking.Core;

/// <summary>
/// Windows-centric utilities class
/// </summary>
public static class Utils
{
    // Timer resolution helpers
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Microsoft.Interoperability", "CA1401:PInvokesShouldNotBeVisible"), System.Diagnostics.CodeAnalysis.SuppressMessage("Microsoft.Security", "CA2118:ReviewSuppressUnmanagedCodeSecurityUsage"), SuppressUnmanagedCodeSecurity]
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod", SetLastError = true)]
    public static extern uint TimeBeginPeriod(uint uMilliseconds);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Microsoft.Interoperability", "CA1401:PInvokesShouldNotBeVisible"), System.Diagnostics.CodeAnalysis.SuppressMessage("Microsoft.Security", "CA2118:ReviewSuppressUnmanagedCodeSecurityUsage"), SuppressUnmanagedCodeSecurity]
    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod", SetLastError = true)]
    public static extern uint TimeEndPeriod(uint uMilliseconds);

    // Proc memory read helpers
    public const int PROCESS_VM_READ = 0x0010;

    [DllImport("kernel32.dll")]
    public static extern IntPtr OpenProcess(int dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll")]
    public static extern bool ReadProcessMemory(int hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, ref int lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteFile(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern uint GetFileAttributes(string lpFileName);
        
    public static readonly bool HasAdmin = !OperatingSystem.IsWindows() || new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        
    public static readonly string UserAccessibleDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VRCFaceTracking");
    public static readonly string PersistentDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VRCFaceTracking");
    public static readonly string CustomLibsDirectory = Path.Combine(PersistentDataDirectory, "CustomLibs");
    
    public static int GetRandomFreePort()
    {
        // Uses TcpListener to bind to a random port by attempting to bind to port zero and letting the OS assign one.
        var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return port;
    }

    private const string K_CHARS = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private static readonly Random Random = new();

    public static string GetRandomChars(int num) => new string(Enumerable.Repeat(K_CHARS, num).Select(s => s[Random.Next(s.Length)]).ToArray());

    public static void KillAllProcessesOfName(string name)
    {
        foreach (var proc in Process.GetProcessesByName(name))
        {
            if (proc.Id == Environment.ProcessId)
            {
                continue;
            }

            try
            {
                proc.Kill(entireProcessTree: true);
                if (!proc.WaitForExit(2000)) 
                {
                    // on windows we can use taskkill /F /T /PID {procId} to force kill a process very aggressively. this has a higher success rate than process.kill!
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                        using var killer = Process.Start(new ProcessStartInfo
                        {
                            FileName = "taskkill",
                            Arguments = $"/F /T /PID {proc.Id}",
                            CreateNoWindow = true,
                            UseShellExecute = false
                        });
                        killer?.WaitForExit(2000);
                    }
                }

            }
            catch
            {
            }
        }
    }

    // from processthreadsapi.h
    const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;

    [Flags]
    public enum ProcessorPowerThrottlingFlags : uint {
        None = 0x0,
        PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1,
        PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4,
    }

    public enum PROCESS_INFORMATION_CLASS {
        ProcessMemoryPriority,                       // MEMORY_PRIORITY_INFORMATION
        ProcessMemoryExhaustionInfo,                 // PROCESS_MEMORY_EXHAUSTION_INFO
        ProcessAppMemoryInfo,                        // APP_MEMORY_INFORMATION
        ProcessInPrivateInfo,                        // BOOLEAN
        ProcessPowerThrottling,                      // PROCESS_POWER_THROTTLING_STATE
        ProcessReservedValue1,                       // Used to be for ProcessActivityThrottlePolicyInfo
        ProcessTelemetryCoverageInfo,                // TELEMETRY_COVERAGE_POINT
        ProcessProtectionLevelInfo,                  // PROCESS_PROTECTION_LEVEL_INFORMATION
        ProcessLeapSecondInfo,                       // PROCESS_LEAP_SECOND_INFO
        ProcessMachineTypeInfo,                      // PROCESS_MACHINE_INFORMATION
        ProcessOverrideSubsequentPrefetchParameter,  // OVERRIDE_PREFETCH_PARAMETER
        ProcessMaxOverridePrefetchParameter,         // OVERRIDE_PREFETCH_PARAMETER
        ProcessInformationClassMax,
    }
        
    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_POWER_THROTTLING_STATE {
        public uint Version;
        public ProcessorPowerThrottlingFlags ControlMask;
        public ProcessorPowerThrottlingFlags StateMask;
    }

    // https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getcurrentprocess
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetCurrentProcess();

    // https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(IntPtr hProcess, PROCESS_INFORMATION_CLASS ProcessInformationClass, ref PROCESS_POWER_THROTTLING_STATE ProcessInformation, uint ProcessInformationSize);

    public static bool DisableProcessThrottling() {
        if (!OperatingSystem.IsWindows())
            return true;

        uint size = (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>();
        
        // disable process throttling to make vrcft work better as a background vr utility app
        // https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation
        var powerThrottlingState = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask =
                ProcessorPowerThrottlingFlags.PROCESS_POWER_THROTTLING_EXECUTION_SPEED |
                ProcessorPowerThrottlingFlags.PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
            StateMask = ProcessorPowerThrottlingFlags.None,
        };

        if (SetProcessInformation(GetCurrentProcess(), PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, ref powerThrottlingState, size))
            return true;

        // older windows versions may reject the timer flag
        powerThrottlingState.ControlMask = ProcessorPowerThrottlingFlags.PROCESS_POWER_THROTTLING_EXECUTION_SPEED;
        return SetProcessInformation(GetCurrentProcess(), PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, ref powerThrottlingState, size);
    }
}
