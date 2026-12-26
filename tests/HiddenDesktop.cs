using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>A Windows desktop nobody can see. Programs run on it for real without touching the user's screen.</summary>
internal sealed class HiddenDesktop : IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr mode, int flags, uint access, IntPtr sa);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO { public int cb; public string r, desktop, title; public int x, y, cx, cy, cc, cr, fill, flags; public short show, cb2; public IntPtr r2, i, o, e; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr process, thread; public int pid, tid; }

    private readonly IntPtr _h;
    private readonly string _name = Environment.GetEnvironmentVariable("TASKSTACK_DESKTOP") ?? "TaskStackTest" + System.Diagnostics.Process.GetCurrentProcess().Id;
    private readonly List<int> _pids = new List<int>();

    /// <summary>Creates the desktop, or joins the one this process was started on.</summary>
    public HiddenDesktop()
    {
        Environment.SetEnvironmentVariable("TASKSTACK_DESKTOP", _name);
        _h = CreateDesktop(_name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (_h == IntPtr.Zero) throw new Win32Exception();
    }

    public System.Diagnostics.Process Start(string exe, string args)
    {
        var si = new STARTUPINFO { desktop = _name };
        si.cb = Marshal.SizeOf(si);
        if (!CreateProcess(exe, new StringBuilder("\"" + exe + "\" " + args), IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, null, ref si, out var pi)) throw new Win32Exception();
        CloseHandle(pi.process); CloseHandle(pi.thread);
        _pids.Add(pi.pid);
        return System.Diagnostics.Process.GetProcessById(pi.pid);
    }

    /// <summary>Also clean up a program that was started by one of ours.</summary>
    public System.Diagnostics.Process Adopt(System.Diagnostics.Process p) { _pids.Add(p.Id); return p; }

    public void Dispose()
    {
        // Only the programs started here.
        foreach (var id in _pids) try { using (var p = System.Diagnostics.Process.GetProcessById(id)) p.Kill(); } catch (ArgumentException) { } catch (InvalidOperationException) { } catch (Win32Exception) { }
        // And anything those left running out of the test folder.
        if (Folder != null)
            foreach (var p in System.Diagnostics.Process.GetProcesses())
                using (p)
                    if (p.Id != System.Diagnostics.Process.GetCurrentProcess().Id && TaskStack.Native.ProcessPath((uint)p.Id)?.StartsWith(Folder + "\\", StringComparison.OrdinalIgnoreCase) == true)
                        try { p.Kill(); } catch (InvalidOperationException) { } catch (Win32Exception) { }
        CloseDesktop(_h);
    }

    /// <summary>This run's own output folder; programs started from inside it are ours to stop.</summary>
    public string Folder;
}
