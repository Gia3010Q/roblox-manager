#pragma warning disable CS8632
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RestSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;

namespace RBX_Alt_Manager.Classes
{
    public static class Presence
    {
        public static Dictionary<UserPresenceType, Color> Colors = new Dictionary<UserPresenceType, Color> {
            { UserPresenceType.Online, Color.FromArgb(255, 0, 162, 255) },
            { UserPresenceType.InGame, Color.FromArgb(255, 2, 183, 87) },
            { UserPresenceType.InStudio, Color.FromArgb(255, 70, 41, 216) }
        };

        public static RestClient PresenceClient = new RestClient("https://presence.roblox.com/");

        private static async Task<List<UserPresence>> FetchPresencesAsync(long[] userIds)
        {
            if (userIds == null || userIds.Length == 0 || !Utilities.IsConnectedToInternet())
                return null;

            Account account = AccountManager.SelectedAccount ?? AccountManager.LastValidAccount;
            if (account == null)
                return null;

            try
            {
                RestRequest request = account.MakeRequest("v1/presence/users", Method.Post).AddJsonBody(new { userIds });
                RestResponse response = await PresenceClient.PostAsync(request);

                if (response == null || !response.IsSuccessful || string.IsNullOrWhiteSpace(response.Content))
                    return null;

                if (JsonConvert.DeserializeObject(response.Content) is JObject data && data["userPresences"] is JArray presencesToken)
                    return presencesToken.ToObject<List<UserPresence>>();
            }
            catch (Exception ex)
            {
                Program.Logger.Error($"[Presence] Request failed: {ex.Message}");
            }

            return null;
        }

        public static async Task UpdatePresence(params long[] UserIds)
        {
            List<UserPresence> presences = await FetchPresencesAsync(UserIds);
            if (presences == null) return;

            List<Account> Updated = new List<Account>();

            foreach (var Presence in presences)
            {
                if (Presence != null && AccountManager.AccountsList.FirstOrDefault(acc => acc.UserID == Presence.userId) is Account account)
                {
                    account.Presence = Presence;
                    Updated.Add(account);
                }
            }

            if (Updated.Count > 0)
                AccountManager.Instance?.InvokeIfRequired(() => AccountManager.Instance.AccountsView.RefreshObjects(Updated));
        }

        public static async Task<Dictionary<long, UserPresence>> GetPresence(params long[] UserIds)
        {
            List<UserPresence> presences = await FetchPresencesAsync(UserIds);
            if (presences == null) return null;

            var Dict = new Dictionary<long, UserPresence>();

            foreach (var Presence in presences)
            {
                if (Presence != null)
                    Dict[Presence.userId] = Presence;
            }

            return Dict;
        }

        public static async Task<UserPresence> GetPresenceSingular(long UserId) => ((await GetPresence(UserId)) is Dictionary<long, UserPresence> Dict && Dict.ContainsKey(UserId)) ? Dict[UserId] : null;
    }

    public class UserPresence
    {
        public UserPresenceType userPresenceType { get; set; }
        public string lastLocation { get; set; }
        public long? placeId { get; set; }
        public long? rootPlaceId { get; set; }
        public string? gameId { get; set; }
        public long? universeId { get; set; }
        public long userId { get; set; }
        public DateTime lastOnline { get; set; }
    }

    public enum UserPresenceType
    {
        Offline,
        Online,
        InGame,
        InStudio
    }
}