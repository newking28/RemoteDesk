using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteDesk
{
    internal static class HostImpersonationWarmup
    {
        private static readonly object Gate = new object();
        private static volatile bool _done;
        private static int _queued;

        public static void Begin()
        {
            if (_done || Interlocked.Exchange(ref _queued, 1) != 0) return;
            try
            {
                ThreadPool.UnsafeQueueUserWorkItem(_ => Ensure(), null);
            }
            catch (Exception ex)
            {
                Log.Warn("Không chuẩn bị trước được quyền người dùng: " + ex.Message);
            }
        }

        public static void Ensure()
        {
            if (_done) return;
            lock (Gate)
            {
                if (_done) return;
                long started = Clock.NowMs;
                int prepared = 0;
                try
                {
                    prepared = Run();
                }
                catch (Exception ex)
                {
                    Log.Warn("Không chuẩn bị trước được quyền người dùng: " + ex.Message);
                }
                finally
                {
                    _done = true;
                }
                Log.Info("Đã chuẩn bị " + prepared + " hàm trước khi dùng quyền người dùng (" + (Clock.NowMs - started) + " ms)");
            }
        }

        private static int Run()
        {
            int prepared = 0;
            Type[] types;
            try
            {
                types = typeof(HostImpersonationWarmup).Assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types ?? new Type[0];
            }
            foreach (var type in types)
            {
                if (type == null) continue;
                Type outer = type;
                while (outer.DeclaringType != null) outer = outer.DeclaringType;
                string name = outer.Name;
                if (name == "FilNative" || name == "HostNative" || name == "SvcNative") PrelinkAll(type);
                if (!RunsInUserContext(outer)) continue;
                prepared += PrepareAll(type);
            }
            WarmFrameworkText();
            return prepared;
        }

        private static bool RunsInUserContext(Type outer)
        {
            string name = outer.Name;
            if (typeof(Component).IsAssignableFrom(outer)) return false;
            if (name == "FileTransferManager" || name.EndsWith("Native", StringComparison.Ordinal)) return false;
            return name.StartsWith("Fil", StringComparison.Ordinal) || name == "FileServer" || name == "HostSystemTools" || name == "ServiceBridge" || name == "SvcUserLauncher";
        }

        private static void PrelinkAll(Type type)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(flags))
            {
                if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
                try { Marshal.Prelink(method); }
                catch (Exception) { }
            }
        }

        private static int PrepareAll(Type type)
        {
            if (type.ContainsGenericParameters || type.IsInterface) return 0;
            int count = 0;
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(flags))
            {
                if (method.IsAbstract || method.ContainsGenericParameters) continue;
                if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0) continue;
                try
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    count++;
                }
                catch (Exception) { }
            }
            foreach (var constructor in type.GetConstructors(flags))
            {
                try
                {
                    RuntimeHelpers.PrepareMethod(constructor.MethodHandle);
                    count++;
                }
                catch (Exception) { }
            }
            return count;
        }

        private static void WarmFrameworkText()
        {
            var samples = new Exception[]
            {
                new UnauthorizedAccessException(),
                new IOException(),
                new FileNotFoundException(),
                new DirectoryNotFoundException(),
                new PathTooLongException(),
                new DriveNotFoundException(),
                new OperationCanceledException(),
                new ArgumentException(),
                new InvalidOperationException(),
                new Win32Exception(5)
            };
            foreach (var sample in samples)
            {
                try { GC.KeepAlive(sample.Message); }
                catch (Exception) { }
            }
            try { GC.KeepAlive(DriveInfo.GetDrives()); }
            catch (Exception) { }
            try { GC.KeepAlive(Directory.GetFiles(Environment.SystemDirectory, "kernel32.dll")); }
            catch (Exception) { }
            try { GC.KeepAlive(new FileInfo(Path.Combine(Environment.SystemDirectory, "kernel32.dll")).Length); }
            catch (Exception) { }
        }
    }
}
