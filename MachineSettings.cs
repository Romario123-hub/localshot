using System;
using Microsoft.Win32;

namespace LocalShot
{
    static class MachineSettings
    {
        const string SnipPath = @"Control Panel\Keyboard";
        const string SnipName = "PrintScreenKeyForSnippingEnabled";
        const string BackupPath = @"Software\LocalShot";

        public static void ClaimPrintScreen()
        {
            using (RegistryKey backup = Registry.CurrentUser.CreateSubKey(BackupPath))
            {
                if (backup != null && backup.GetValue("SnipHadValue") == null)
                {
                    object current = null;
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SnipPath, false))
                    {
                        if (key != null)
                            current = key.GetValue(SnipName);
                    }
                    if (current == null)
                        backup.SetValue("SnipHadValue", 0, RegistryValueKind.DWord);
                    else
                    {
                        backup.SetValue("SnipHadValue", 1, RegistryValueKind.DWord);
                        backup.SetValue("SnipValue", Convert.ToInt32(current), RegistryValueKind.DWord);
                    }
                }
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SnipPath))
            {
                if (key != null)
                    key.SetValue(SnipName, 0, RegistryValueKind.DWord);
            }
        }

        public static void RestorePrintScreen()
        {
            int had = 0;
            int value = 1;
            using (RegistryKey backup = Registry.CurrentUser.OpenSubKey(BackupPath, false))
            {
                if (backup != null)
                {
                    object hadValue = backup.GetValue("SnipHadValue");
                    object stored = backup.GetValue("SnipValue");
                    if (hadValue != null)
                        had = Convert.ToInt32(hadValue);
                    if (stored != null)
                        value = Convert.ToInt32(stored);
                }
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SnipPath))
            {
                if (key == null)
                    return;
                if (had == 0)
                    key.DeleteValue(SnipName, false);
                else
                    key.SetValue(SnipName, value, RegistryValueKind.DWord);
            }
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(BackupPath, false);
            }
            catch
            {
            }
        }
    }
}
