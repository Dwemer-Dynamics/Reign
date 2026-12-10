using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using static Reign.Client.Platform.Integration.ReignServerClient;

namespace Reign.Client.Court.Integration
{
    internal static class ReignFamilyVisitClient
    {
        internal static Task<JObject> PostFamilyVisitAsync(JObject payload) => PostJsonAsync("/court/life/family", payload);
    }
}
