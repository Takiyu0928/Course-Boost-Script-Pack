using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TimeSaver.Core
{
    internal static class ProcessTree
    {
        private const uint SnapshotProcesses = 2;
        private const int NoMoreFiles = 18;

        // PROCESSENTRY32W (tlhelp32.h). The snapshot only supplies ancestry, so verify each
        // candidate's creation time and keep its process handle open until the caller is done.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size;
            public uint Usage;
            public int ProcessId;
            public UIntPtr DefaultHeap;
            public uint ModuleId;
            public uint Threads;
            public int ParentId;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string Executable;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32FirstW", ExactSpelling = true)]
        private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32NextW", ExactSpelling = true)]
        private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

        public static bool Collect(Process root, List<Process> descendants)
        {
            DateTime beforeSnapshot = DateTime.UtcNow;
            Dictionary<int, List<int>> byParent = new Dictionary<int, List<int>>();
            using (SafeFileHandle snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0))
            {
                if (snapshot.IsInvalid) return false;
                ProcessEntry entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                if (!Process32First(snapshot, ref entry)) return false;
                do
                {
                    if (entry.ProcessId <= 0 || entry.ProcessId == entry.ParentId) continue;
                    List<int> children;
                    if (!byParent.TryGetValue(entry.ParentId, out children))
                    {
                        children = new List<int>();
                        byParent.Add(entry.ParentId, children);
                    }
                    children.Add(entry.ProcessId);
                } while (Process32Next(snapshot, ref entry));
                if (Marshal.GetLastWin32Error() != NoMoreFiles) return false;
            }

            bool complete = true;
            HashSet<int> seen = new HashSet<int> { root.Id };
            foreach (Process child in descendants) seen.Add(child.Id);
            for (int i = -1; i < descendants.Count; i++)
            {
                Process parent = i < 0 ? root : descendants[i];
                List<int> children;
                if (!byParent.TryGetValue(parent.Id, out children)) continue;
                DateTime parentStart = parent.StartTime.ToUniversalTime();
                foreach (int pid in children)
                {
                    if (!seen.Add(pid)) continue;
                    Process child = null;
                    try
                    {
                        child = Process.GetProcessById(pid);
                        if (child.Handle == IntPtr.Zero || child.HasExited) continue;
                        DateTime childStart = child.StartTime.ToUniversalTime();
                        if (childStart <= parentStart || childStart > beforeSnapshot) continue;
                        descendants.Add(child);
                        child = null;
                    }
                    catch (ArgumentException) { }  // The process exited before its handle was opened.
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { complete = false; }
                    finally { if (child != null) child.Dispose(); }
                }
            }
            return complete;
        }
    }
}
