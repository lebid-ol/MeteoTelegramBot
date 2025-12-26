using System.Globalization;
using System.Text.Json;

namespace MeteoTelegramApi.Services
{
    public class WeatherService
    {
        private readonly HttpClient _forecast;
        private readonly HttpClient _geo;

        public WeatherService(IHttpClientFactory factory)
        {
            _forecast = factory.CreateClient("forecast");
            _geo = factory.CreateClient("geo");
        }

        public async Task<GeoResult?> GeocodeAsync(string city, CancellationToken ct = default)
        {
            var url = $"v1/search?name={Uri.EscapeDataString(city)}&count=1&language=ru&format=json";

            var resp = await _geo.GetAsync(url, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                Console.WriteLine("Open-Meteo geocoding error: " + json);
                return null;
            }

            var data = JsonSerializer.Deserialize<GeoResponse>(json, JsonOpts);
            var r = data?.results?.FirstOrDefault();
            if (r is null) return null;

            return new GeoResult(
                Name: r.name ?? city,
                Country: r.country ?? "",
                Admin1: r.admin1 ?? "",
                Latitude: r.latitude,
                Longitude: r.longitude
            );
        }

        public async Task<ForecastResult?> GetForecastAsync(double lat, double lon, CancellationToken ct = default)
        {
            // IMPORTANT: InvariantCulture чтобы в URL были точки, а не запятые
            var latStr = lat.ToString(CultureInfo.InvariantCulture);
            var lonStr = lon.ToString(CultureInfo.InvariantCulture);

            var url =
                $"v1/forecast?latitude={latStr}&longitude={lonStr}" +
                $"&hourly=temperature_2m,wind_speed_10m" +
                $"&current=temperature_2m,wind_speed_10m" +
                $"&timezone=auto";

            var resp = await _forecast.GetAsync(url, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                Console.WriteLine("Open-Meteo forecast error: " + json);
                return null;
            }

            var data = JsonSerializer.Deserialize<ForecastResponse>(json, JsonOpts);

            if (data?.hourly?.time is null ||
                data.hourly.temperature_2m is null ||
                data.hourly.wind_speed_10m is null)
                return null;

            return new ForecastResult(
                Time: data.hourly.time,
                Temp: data.hourly.temperature_2m,
                Wind: data.hourly.wind_speed_10m,
                CurrentTemp: data.current?.temperature_2m,
                CurrentWind: data.current?.wind_speed_10m
            );
        }

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true
        };

        // ===== DTOs (внутренние) =====
        private sealed class GeoResponse
        {
            public List<GeoItem>? results { get; set; }
        }

        private sealed class GeoItem
        {
            public string? name { get; set; }
            public string? country { get; set; }
            public string? admin1 { get; set; }
            public double latitude { get; set; }
            public double longitude { get; set; }
        }

        private sealed class ForecastResponse
        {
            public CurrentBlock? current { get; set; }
            public HourlyBlock? hourly { get; set; }
        }

        private sealed class CurrentBlock
        {
            public double? temperature_2m { get; set; }
            public double? wind_speed_10m { get; set; }
        }

        private sealed class HourlyBlock
        {
            public List<string>? time { get; set; }
            public List<double>? temperature_2m { get; set; }
            public List<double>? wind_speed_10m { get; set; }
        }
    }

    // ===== Публичные модели результата =====
    public record GeoResult(string Name, string Country, string Admin1, double Latitude, double Longitude);

    public record ForecastResult(
        List<string> Time,
        List<double> Temp,
        List<double> Wind,
        double? CurrentTemp,
        double? CurrentWind
    );
}
