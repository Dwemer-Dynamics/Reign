using System.Globalization;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Reign.Client.Platform.Integration
{
    public static partial class ReignServerClient
    {
        private const int DefaultLocalSightingDistance = 15;
        private static int _confirmedLocalSightingDistance;

        internal static int LocalSightingDistance
            => TryGetLocalSightingDistance(out int distance) ? distance : DefaultLocalSightingDistance;

        internal static bool TryGetLocalSightingDistance(out int distance)
        {
            int confirmed = Volatile.Read(ref _confirmedLocalSightingDistance);
            distance = confirmed == 0 ? DefaultLocalSightingDistance : confirmed;
            return confirmed != 0;
        }

        internal static void SetLocalSightingDistance(JToken value)
        {
            int confirmed = 0;
            if (value?.Type == JTokenType.Integer
                && int.TryParse(value.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out int units)
                && units >= 5 && units <= 50)
                confirmed = units;

            Volatile.Write(ref _confirmedLocalSightingDistance, confirmed);
        }
    }
}
