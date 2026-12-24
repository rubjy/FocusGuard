using Microsoft.Win32;

namespace FocusGuard
{
    internal interface IRegistryValues
    {
        object Get(string path, string name);
        string[] Names(string path);
        void Put(string path, string name, object value);
        void Remove(string path, string name);
    }

    internal sealed class RegistryValues : IRegistryValues
    {
        readonly RegistryKey root;
        public RegistryValues(RegistryKey key)
        {
            root = key;
        }

        public object Get(string path, string name)
        {
            using (var k = root.OpenSubKey(path))
                return k == null ? null : k.GetValue(name);
        }

        public string[] Names(string path)
        {
            using (var k = root.OpenSubKey(path))
                return k == null ? new string[0] : k.GetValueNames();
        }

        public void Put(string path, string name, object value)
        {
            using (var k = root.CreateSubKey(path))
            {
                k.SetValue(name, value);
                k.Flush();
            }
        }

        public void Remove(string path, string name)
        {
            using (var k = root.OpenSubKey(path, true))
                if (k != null)
                    k.DeleteValue(name, false);
        }
    }
}
