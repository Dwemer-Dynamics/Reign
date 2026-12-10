using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using static Reign.Client.Platform.Integration.ReignServerClient;

namespace Reign.Client.Diplomacy.Integration
{
    internal static class ReignClanAccordsClient
    {
        internal static Task<JObject> SyncClanAccordsAsync(JObject payload) => PostJsonAsync("/clan-accords/sync", payload);
    }
}
