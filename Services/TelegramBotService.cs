using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;


namespace MeteoTelegramApi.Services
{

    public class TelegramBotService : BackgroundService
    {
        private readonly ITelegramBotClient _bot;
        private readonly WeatherService _weather;

        public TelegramBotService(ITelegramBotClient bot, WeatherService weather)
        {
            _bot = bot;
            _weather = weather;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _bot.StartReceiving(
                HandleUpdateAsync,
                HandleErrorAsync,
                new ReceiverOptions { AllowedUpdates = Array.Empty<UpdateType>() },
                stoppingToken
            );

            var me = await _bot.GetMeAsync(stoppingToken);
            Console.WriteLine($"Telegram bot started: @{me.Username}");
        }

        private async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
        {
            if (update.Message?.Text is null) return;

            var chatId = update.Message.Chat.Id;
            var text = update.Message.Text.Trim();

            if (text == "/start")
            {
                await bot.SendTextMessageAsync(
                    chatId,
                    "Напиши город (например: Kyiv) или команду:\n/weather Kyiv",
                    cancellationToken: ct);
                return;
            }

            if (text.StartsWith("/weather", StringComparison.OrdinalIgnoreCase))
            {
                var city = text.Replace("/weather", "", StringComparison.OrdinalIgnoreCase).Trim();
                if (string.IsNullOrWhiteSpace(city))
                {
                    await bot.SendTextMessageAsync(chatId, "Формат: /weather Kyiv", cancellationToken: ct);
                    return;
                }

                await SendWeather(chatId, city, ct);
                return;
            }

            // Если просто текст — считаем, что это город
            await SendWeather(chatId, text, ct);
        }

        private async Task SendWeather(long chatId, string city, CancellationToken ct)
        {
            await _bot.SendChatActionAsync(chatId, ChatAction.Typing, cancellationToken: ct);

            var geo = await _weather.GeocodeAsync(city, ct);
            if (geo is null)
            {
                await _bot.SendTextMessageAsync(chatId, $"Не нашёл город: {city}", cancellationToken: ct);
                return;
            }

            var forecast = await _weather.GetForecastAsync(geo.Latitude, geo.Longitude, ct);
            if (forecast is null)
            {
                await _bot.SendTextMessageAsync(chatId, "Не получилось получить прогноз.", cancellationToken: ct);
                return;
            }

            var place = BuildPlace(geo);
            var nowLine = BuildNowLine(forecast);
            var nextLines = BuildNextHours(forecast, 6); // ближайшие 6 часов

            var msg =
                $"🌍 {place}\n" +
                $"📍 {geo.Latitude:F4}, {geo.Longitude:F4}\n\n" +
                $"{nowLine}\n\n" +
                $"🕒 Ближайшие часы:\n{nextLines}";

            await _bot.SendTextMessageAsync(chatId, msg, cancellationToken: ct);
        }

        private static string BuildPlace(GeoResult geo)
        {
            var parts = new List<string> { geo.Name };
            if (!string.IsNullOrWhiteSpace(geo.Admin1)) parts.Add(geo.Admin1);
            if (!string.IsNullOrWhiteSpace(geo.Country)) parts.Add(geo.Country);
            return string.Join(", ", parts);
        }

        private static string BuildNowLine(ForecastResult f)
        {
            if (f.CurrentTemp is not null && f.CurrentWind is not null)
                return $"🌡 Сейчас: {f.CurrentTemp:0.#}°C, 💨 ветер {f.CurrentWind:0.#} м/с";

            // Фолбэк: берём первую точку hourly
            if (f.Temp.Count > 0 && f.Wind.Count > 0 && f.Time.Count > 0)
                return $"🌡 Ближайшее: {f.Temp[0]:0.#}°C, 💨 {f.Wind[0]:0.#} м/с (в {ShortTime(f.Time[0])})";

            return "🌡 Сейчас: данных нет";
        }

        private static string BuildNextHours(ForecastResult f, int hours)
        {
            var n = Math.Min(hours, Math.Min(f.Time.Count, Math.Min(f.Temp.Count, f.Wind.Count)));
            if (n <= 0) return "нет данных";

            var lines = new List<string>(n);
            for (int i = 0; i < n; i++)
            {
                lines.Add($"• {ShortTime(f.Time[i])}: {f.Temp[i]:0.#}°C, ветер {f.Wind[i]:0.#} м/с");
            }
            return string.Join("\n", lines);
        }

        private static string ShortTime(string iso)
        {
            // iso часто вида "2025-12-26T18:00"
            var tIndex = iso.IndexOf('T');
            if (tIndex >= 0 && iso.Length >= tIndex + 6)
                return iso.Substring(tIndex + 1, 5);
            return iso;
        }

        private Task HandleErrorAsync(ITelegramBotClient bot, Exception ex, CancellationToken ct)
        {
            Console.WriteLine(ex.ToString());
            return Task.CompletedTask;
        }
    }

}
