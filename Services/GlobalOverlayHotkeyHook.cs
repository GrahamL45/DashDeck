using System.Runtime.InteropServices;

namespace DashDeck.Services;

internal sealed class GlobalOverlayHotkeyHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int VkControl = 0x11;
    private const int VkShift = 0x10;
    private const uint LlkhfUp = 0x80;
    private readonly int _virtualKeyCode;
    private readonly bool _requireControl;
    private readonly bool _requireShift;
    private readonly LowLevelKeyboardProc _callback;
    private IntPtr _hook;
    private bool _keyDown;
    private bool _disposed;

    public Func<bool>? IsEnabled { get; set; }
    public event EventHandler? HotkeyPressed;

    public GlobalOverlayHotkeyHook(int virtualKeyCode, bool requireControl = false, bool requireShift = false)
    {
        _virtualKeyCode = virtualKeyCode;
        _requireControl = requireControl;
        _requireShift = requireShift;
        _callback = HookCallback;
        _hook = NativeMethods.SetWindowsHookEx(WhKeyboardLl, _callback, IntPtr.Zero, 0);
        if (_hook == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),
                "Could not register the global overlay hotkey.");
    }

    private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var message = unchecked((int)wParam.ToInt64());
            var key = Marshal.PtrToStructure<KeyboardData>(lParam);
            if (key.VirtualKey == _virtualKeyCode)
            {
                if (message is WmKeyUp or WmSysKeyUp || (key.Flags & LlkhfUp) != 0)
                    _keyDown = false;
                else if (message is WmKeyDown or WmSysKeyDown)
                {
                    var isFirstPress = !_keyDown;
                    _keyDown = true;
                    var modifiersMatch = (!_requireControl || IsKeyPressed(VkControl))
                        && (!_requireShift || IsKeyPressed(VkShift));
                    if (modifiersMatch && IsEnabled?.Invoke() == true)
                    {
                        if (isFirstPress)
                            HotkeyPressed?.Invoke(this, EventArgs.Empty);
                        return new IntPtr(1);
                    }
                }
            }
        }

        return NativeMethods.CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static bool IsKeyPressed(int virtualKey) => GetAsyncKeyState(virtualKey) < 0;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_hook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        GC.SuppressFinalize(this);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardData
    {
        public int VirtualKey;
        public int ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

    private static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SetWindowsHookEx(int hookId, LowLevelKeyboardProc callback,
            IntPtr module, uint threadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
