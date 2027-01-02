// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Linux;

// Use the distro Secret Service client directly. A password never becomes a
// process argument or environment variable. Nothing is loaded until requested.
internal sealed class LinuxCredentials(string profile) : DesktopCredentials(profile)
{
    public override string Name => "Secret Service";

    protected override string? Access(Operation operation, string key, string? secret, CancellationToken token)
    {
        using var attributes = new Attributes();
        attributes.Add("application", "org.pcllf.ModernPreview");
        attributes.Add("account", key);
        var cancel = g_cancellable_new();
        try
        {
            using var registration = token.Register(() => g_cancellable_cancel(cancel));
            token.ThrowIfCancellationRequested();
            nint error;
            switch (operation)
            {
                case Operation.Read:
                    var password = secret_password_lookupv_sync(0, attributes.Table, cancel, out error);
                    Check(error);
                    if (password == 0) return null;
                    try { return Marshal.PtrToStringUTF8(password); }
                    finally { secret_password_free(password); }
                case Operation.Save:
                    var stored = secret_password_storev_sync(0, attributes.Table, "default",
                        "PCL Living Fork · Modern Preview", secret!, cancel, out error);
                    Check(error);
                    if (stored == 0) throw new IOException();
                    break;
                case Operation.Remove:
                    secret_password_clearv_sync(0, attributes.Table, cancel, out error);
                    Check(error);
                    // Clear may skip locked items. Do not report logout as complete if
                    // the original credential is still accessible.
                    var remaining = secret_password_lookupv_sync(0, attributes.Table, cancel, out error);
                    Check(error);
                    if (remaining != 0) { secret_password_free(remaining); throw new IOException(); }
                    break;
            }
            return null;
        }
        finally { g_object_unref(cancel); }
    }

    private static void Check(nint error)
    {
        if (error == 0) return;
        g_error_free(error);
        throw new IOException();
    }

    private sealed class Attributes : IDisposable
    {
        internal readonly nint Table = g_hash_table_new(0, 0);
        private readonly List<nint> pointers = [];
        private nint Copy(string value)
        {
            var item = Marshal.StringToCoTaskMemUTF8(value);
            pointers.Add(item);
            return item;
        }
        internal void Add(string name, string value) => g_hash_table_insert(Table, Copy(name), Copy(value));
        public void Dispose()
        {
            g_hash_table_destroy(Table);
            foreach (var pointer in pointers) Marshal.FreeCoTaskMem(pointer);
        }
    }

    private const string Secret = "libsecret-1.so.0", Glib = "libglib-2.0.so.0", Gio = "libgio-2.0.so.0";
    [DllImport(Glib)] private static extern nint g_hash_table_new(nint hash, nint equal);
    [DllImport(Glib)] private static extern int g_hash_table_insert(nint table, nint key, nint value);
    [DllImport(Glib)] private static extern void g_hash_table_destroy(nint table);
    [DllImport(Glib)] private static extern void g_error_free(nint error);
    [DllImport(Gio)] private static extern nint g_cancellable_new();
    [DllImport(Gio)] private static extern void g_cancellable_cancel(nint cancel);
    [DllImport("libgobject-2.0.so.0")] private static extern void g_object_unref(nint value);
    [DllImport(Secret)] private static extern nint secret_password_lookupv_sync(nint schema, nint attributes,
        nint cancel, out nint error);
    [DllImport(Secret)] private static extern int secret_password_storev_sync(nint schema, nint attributes,
        string collection, string label, string password, nint cancel, out nint error);
    [DllImport(Secret)] private static extern int secret_password_clearv_sync(nint schema, nint attributes,
        nint cancel, out nint error);
    [DllImport(Secret)] private static extern void secret_password_free(nint value);
}
