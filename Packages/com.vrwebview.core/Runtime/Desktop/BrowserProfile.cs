#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.IO;

namespace VrWebView.Desktop
{
    /// <summary>
    /// A private user-data-dir that no other surface (or Unity process) is using. The first free numbered
    /// profile is reused between runs so cookies and logins persist.
    /// </summary>
    sealed class BrowserProfile : IDisposable
    {
        const int PersistentSlots = 8;

        FileStream _lock;
        bool _temporary;

        public string Directory { get; private set; }
        /// <summary>Numbered slot, or PersistentSlots and above for throwaway profiles.</summary>
        public int Slot { get; private set; }

        public static BrowserProfile Acquire(string root, int firstSlot)
        {
            System.IO.Directory.CreateDirectory(root);
            for (var slot = firstSlot; slot < PersistentSlots; slot++)
            {
                var directory = Path.Combine(root, "profile-" + slot);
                try
                {
                    var handle = new FileStream(directory + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                        FileShare.None, 1, FileOptions.DeleteOnClose);
                    System.IO.Directory.CreateDirectory(directory);
                    return new BrowserProfile { _lock = handle, Directory = directory, Slot = slot };
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            var unique = Path.Combine(root, "profile-temp-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(unique);
            return new BrowserProfile { Directory = unique, Slot = PersistentSlots, _temporary = true };
        }

        /// <summary>Call only after the browser using this profile has exited.</summary>
        public void Dispose()
        {
            _lock?.Dispose();
            _lock = null;
            if (!_temporary) return;
            _temporary = false;
            try { System.IO.Directory.Delete(Directory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
#endif
