using System.Runtime.InteropServices;

namespace FaceGuard.Services;

/// <summary>
/// Locks the active Windows workstation session via user32.dll.
/// Windows Hello or the user's Windows credentials handle unlocking.
/// </summary>
public sealed class WindowsSystemLock : IWorkstationLocker
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    public bool Lock() => LockWorkStation();
}
