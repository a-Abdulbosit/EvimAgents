using System.Globalization;
using Evim_agent_bot.Models;

namespace Evim_agent_bot.Services;

public static class Geo
{
    /// <summary>Tashkent city and the ring road area. For now day routes only cover Tashkent.</summary>
    public static bool InTashkent(double lat, double lng) => lat is >= 41.17 and <= 41.45 && lng is >= 69.10 and <= 69.50;

    /// <summary>Is the point inside the polygon ([lng, lat] points)? Ray casting.</summary>
    public static bool InPolygon(double lat, double lng, double[][] polygon)
    {
        var inside = false;
        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
        {
            double xi = polygon[i][0], yi = polygon[i][1], xj = polygon[j][0], yj = polygon[j][1];
            if ((yi > lat) != (yj > lat) && lng < (xj - xi) * (lat - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    /// <summary>Distance in meters between two points.</summary>
    public static double DistanceM(double lat1, double lng1, double lat2, double lng2)
    {
        const double R = 6371000;
        static double Rad(double d) => d * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLng = Rad(lng2 - lng1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>
    /// Orders shops into a short walking/driving order: always go to the nearest shop not yet visited.
    /// Overdue shops are not pushed ahead; the agent sees the overdue flag on each stop.
    /// </summary>
    public static List<ShopSummary> NearestNeighbourOrder(IEnumerable<ShopSummary> shops, double startLat, double startLng)
    {
        var left = shops.ToList();
        var ordered = new List<ShopSummary>(left.Count);
        double lat = startLat, lng = startLng;
        while (left.Count > 0)
        {
            var next = left.MinBy(s => DistanceM(lat, lng, s.Latitude, s.Longitude))!;
            ordered.Add(next);
            left.Remove(next);
            (lat, lng) = (next.Latitude, next.Longitude);
        }
        return ordered;
    }

    /// <summary>Yandex Maps link with a route from the start through the first stops (Yandex allows a limited number of points).</summary>
    public static string YandexRouteUrl(double startLat, double startLng, IEnumerable<ShopSummary> stops, int maxStops = 8)
    {
        static string P(double lat, double lng) =>
            $"{lat.ToString("F6", CultureInfo.InvariantCulture)},{lng.ToString("F6", CultureInfo.InvariantCulture)}";
        var points = new[] { P(startLat, startLng) }.Concat(stops.Take(maxStops).Select(s => P(s.Latitude, s.Longitude)));
        return "https://yandex.uz/maps/?rtt=auto&rtext=" + string.Join("~", points);
    }
}
