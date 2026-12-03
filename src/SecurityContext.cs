using System.Runtime.InteropServices;

namespace BatteryTray;

internal static class SecurityContext
{
    public static bool IsLowIntegrity()
    {
        IntPtr token = IntPtr.Zero;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out token))
            {
                return false;
            }

            GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out uint length);
            if (length == 0)
            {
                return false;
            }

            buffer = Marshal.AllocHGlobal((int)length);
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, length, out _))
            {
                return false;
            }

            IntPtr sid = Marshal.ReadIntPtr(buffer, 0);
            if (!ConvertSidToStringSidW(sid, out IntPtr sidText))
            {
                return false;
            }

            try
            {
                string? value = Marshal.PtrToStringUni(sidText);
                const string prefix = "S-1-16-";
                if (value is null ||
                    !value.StartsWith(prefix, StringComparison.Ordinal) ||
                    !int.TryParse(value.AsSpan(prefix.Length), out int integrityRid))
                {
                    return false;
                }

                return integrityRid < 0x2000;
            }
            finally
            {
                LocalFree(sidText);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }

            if (token != IntPtr.Zero)
            {
                CloseHandle(token);
            }
        }
    }

    private const uint TokenQuery = 0x0008;
    private const int TokenIntegrityLevel = 25;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(
        IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation,
        uint tokenInformationLength, out uint returnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ConvertSidToStringSidW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr stringSid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
