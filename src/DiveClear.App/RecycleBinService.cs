using System.IO;
using System.Runtime.InteropServices;

namespace DiveClear.App;

public static class RecycleBinService
{
    public static async Task MoveAsync(string path) => await MoveTrackedAsync(path);

    internal static Task<string?> MoveTrackedAsync(string path) => OnShellThread(() => Move(Path.GetFullPath(path)));

    internal static Task<string> RestoreAsync(string path, string recycledItem) =>
        OnShellThread(() => Transfer(Path.GetFullPath(path), recycledItem, copy: false));

    internal static async Task<ViewingCopy> CopyForViewingAsync(string path, string recycledItem)
    {
        string directory = Path.Combine(Path.GetTempPath(), "SeaClear-view-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var copy = new ViewingCopy(Path.Combine(directory, Path.GetFileName(path)));
        try
        {
            string copied = await OnShellThread(() => Transfer(copy.Path, recycledItem, copy: true));
            return new ViewingCopy(copied);
        }
        catch
        {
            await copy.DisposeAsync();
            throw;
        }
    }

    internal sealed class ViewingCopy(string path) : IAsyncDisposable
    {
        public string Path { get; } = path;

        public async ValueTask DisposeAsync()
        {
            // Canceled video seeks can still be releasing their decoder's file handle.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Delete(Path);
                    string directory = System.IO.Path.GetDirectoryName(Path)!;
                    if (Directory.Exists(directory))
                        Directory.Delete(directory);
                    return;
                }
                catch (IOException) when (attempt < 40) { await Task.Delay(50); }
            }
        }
    }

    private static Task<T> OnShellThread<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(action());
            }
            catch (Exception ex) { completion.SetException(ex); }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static string? Move(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("The source file no longer exists.", path);
        var operation = (IFileOperation)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), throwOnError: true)!)!;
        IShellItem? item = null;
        try
        {
            var id = typeof(IShellItem).GUID;
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out item));
            // RECYCLEONDELETE requests recycling but still deletes permanently where there is no Recycle Bin, such as
            // network folders. The sink refuses those deletions.
            operation.SetOperationFlags(0x00080000 | 0x00100000 | 0x20000000 | 0x00000400 | 0x00000004 | 0x00000010 | 0x00002000);
            var sink = new OperationSink();
            operation.DeleteItem(item, sink);
            try { operation.PerformOperations(); }
            catch (Exception ex) when (sink.RefusedPermanentDelete)
            {
                throw new IOException("Windows has no Recycle Bin for this location. The original was kept.", ex);
            }
            operation.GetAnyOperationsAborted(out bool aborted);
            if (aborted || File.Exists(path))
                throw new IOException("The file could not be moved to the Recycle Bin. The original was kept.");
            return sink.ResultPath;
        }
        finally
        {
            if (item is not null)
                Marshal.FinalReleaseComObject(item);
            Marshal.FinalReleaseComObject(operation);
        }
    }

    private static string Transfer(string path, string recycledItem, bool copy)
    {
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("The original location is already occupied. Move or rename that file before restoring this one.");
        var operation = (IFileOperation)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), throwOnError: true)!)!;
        IShellItem? item = null, folder = null;
        try
        {
            var id = typeof(IShellItem).GUID;
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(recycledItem, IntPtr.Zero, ref id, out item));
            string directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(directory, IntPtr.Zero, ref id, out folder));
            // Rename on collision also protects a file created after the initial existence check.
            operation.SetOperationFlags(0x00100000 | 0x00000400 | 0x00000004 | 0x00000008 | 0x00000200);
            var sink = new OperationSink();
            if (copy)
                operation.CopyItem(item, folder, Path.GetFileName(path), sink);
            else
                operation.MoveItem(item, folder, Path.GetFileName(path), sink);
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if (aborted || sink.ResultPath is not { } restored || !File.Exists(restored))
                throw new IOException($"The file could not be {(copy ? "copied for viewing" : "restored")}. It may have been removed from the Recycle Bin.");
            return restored;
        }
        finally
        {
            if (folder is not null)
                Marshal.FinalReleaseComObject(folder);
            if (item is not null)
                Marshal.FinalReleaseComObject(item);
            Marshal.FinalReleaseComObject(operation);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr binding, ref Guid id,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint displayName, out IntPtr name);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class OperationSink : IFileOperationProgressSink
    {
        public string? ResultPath { get; private set; }
        public bool RefusedPermanentDelete { get; private set; }

        private void Capture(int result, IShellItem? item)
        {
            if (result < 0 || item is null)
                return;
            item.GetDisplayName(0x80028000, out var name); // SIGDN_DESKTOPABSOLUTEPARSING
            try { ResultPath = Marshal.PtrToStringUni(name); }
            finally { Marshal.FreeCoTaskMem(name); }
        }

        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void PreRenameItem(uint flags, IShellItem item, string name) { }
        public void PostRenameItem(uint flags, IShellItem item, string name, int result, IShellItem? created) { }
        public void PreMoveItem(uint flags, IShellItem item, IShellItem destination, string name) { }
        public void PostMoveItem(uint flags, IShellItem item, IShellItem destination, string name, int result, IShellItem? created)
            => Capture(result, created);
        public void PreCopyItem(uint flags, IShellItem item, IShellItem destination, string name) { }
        public void PostCopyItem(uint flags, IShellItem item, IShellItem destination, string name, int result, IShellItem? created)
            => Capture(result, created);
        public void PreDeleteItem(uint flags, IShellItem item)
        {
            if ((flags & 0x80) != 0) // TSF_DELETE_RECYCLE_IF_POSSIBLE
                return;
            RefusedPermanentDelete = true;
            Marshal.ThrowExceptionForHR(unchecked((int)0x80004004)); // E_ABORT stops the deletion.
        }
        public void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created) => Capture(result, created);
        public void PreNewItem(uint flags, IShellItem destination, string name) { }
        public void PostNewItem(uint flags, IShellItem destination, string name, string template, uint attributes, int result, IShellItem? created) { }
        public void UpdateProgress(uint total, uint completed) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        void StartOperations();
        void FinishOperations(int result);
        void PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        void PreMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void PostMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        void PreCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void PostCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        void PreDeleteItem(uint flags, IShellItem item);
        void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
        void PreNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void PostNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IShellItem? created);
        void UpdateProgress(uint total, uint completed);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        // Unused methods retain their native vtable slots.
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow();
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
        void MoveItems();
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
        void CopyItems();
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
