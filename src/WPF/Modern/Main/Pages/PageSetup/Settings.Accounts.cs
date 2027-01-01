using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace PCL
{
    public partial class Settings
    {
        private static readonly object SharedAccountSync = LauncherApplicationServices.Session.Accounts.SyncRoot;

        internal static Dictionary<string, string> PlanLegacyMicrosoftUpgrade(IDictionary<string, string> Raw, string DeviceIdentify)
        {
            return Backend.PlanLegacyMicrosoftUpgrade(Raw, DeviceIdentify);
        }
        internal static void EnsureMicrosoftCacheUpgrade()
        {
            Backend.EnsureMicrosoftCacheUpgrade();
        }
        internal static Dictionary<string, object> AccountSnapshot(string Prefix)
        {
            return Backend.AccountSnapshot(Prefix);
        }
        internal static (string Name, string Uuid) ReadMicrosoftSkinFields()
        {
            lock (SharedAccountSync)
            {
                return (Get<string>("CacheMsV2Name") ?? "", Get<string>("CacheMsV2Uuid") ?? "");
            }
        }
        private static void WriteAccountValues(IDictionary<string, object> Values)
        {
            Backend.WriteAccountValues(Values);
        }

        internal static void WriteSkinSiteAccounts(string value)
        {
            try { WriteAccountValues(new Dictionary<string, object> { ["LfSkinSites"] = value }); }
            catch { throw new InvalidOperationException("保存外置登录账号失败。"); }
        }
        public static JObject UpdateMicrosoftAccounts(Action<JObject> Change)
        {
            JObject result = null;
            LauncherApplicationServices.Session.Accounts.Change(() => result = Backend.UpdateMicrosoftAccounts(Change));
            return result;
        }
        public static void SaveMicrosoftSession(IDictionary<string, object> Values, string PreviousName, Func<bool> Canceled = null)
        {
            LauncherApplicationServices.Session.Accounts.Change(() => CommitMicrosoftSession(Values, PreviousName, Canceled));
        }
        // The provider already owns AccountRequest.Commit and its generation.
        internal static void CommitMicrosoftSession(IDictionary<string, object> Values, string PreviousName, Func<bool> Canceled)
        {
            Backend.SaveMicrosoftSession(Values, PreviousName, Canceled);
        }
        public static void SaveAccountGroup(IDictionary<string, object> Values, Func<bool> Canceled = null)
        {
            if (System.Linq.Enumerable.Any(Values.Keys, ChangesAccount))
                LauncherApplicationServices.Session.Accounts.Change(() => Backend.SaveAccountGroup(Values, Canceled));
            else Backend.SaveAccountGroup(Values, Canceled);
        }
        public static List<string> UpdateLegacyNames(Action<List<string>> Change)
        {
            List<string> result = null;
            LauncherApplicationServices.Session.Accounts.Change(() => result = Backend.UpdateLegacyNames(Change));
            return result;
        }
        internal static void CommitLegacyName(Action<List<string>> change) => Backend.UpdateLegacyNames(change);
        public static Dictionary<string, string> UpdateServerAccounts(string Token, string Name, string Password, bool Remove)
        {
            return Backend.UpdateServerAccounts(Token, Name, Password, Remove);
        }
    }
}
