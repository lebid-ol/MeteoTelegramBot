using System.Diagnostics;
using Minio;
using Minio.DataModel.Args;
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
        private readonly IMinioClient _minioClient;

        public TelegramBotService(ITelegramBotClient bot, WeatherService weather)
        {
            _bot = bot;
            _weather = weather;
            _minioClient = new MinioClient()
                .WithEndpoint("localhost:9000")
                .WithCredentials("minioadmin", "minioadmin") 
                .WithSSL(false)
                .Build();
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
            var message = update.Message;
            if (message is null) return;

            var chatId = message.Chat.Id;

            // 1) Сначала фото (у фото Text == null)
            if (message.Type == MessageType.Photo && message.Photo?.Length > 0)
            {
                await HandlePhoto(bot, message, ct);
                return;
            }

            // 2) Потом текст
            var text = message.Text?.Trim();
            if (string.IsNullOrWhiteSpace(text)) return;

            if (text == "/start")
            {
                await bot.SendTextMessageAsync(
                    chatId,
                    "Напиши город (например: Kyiv) или команду:\n/weather Kyiv.\n\nИли пришли фото — я залью в MinIO.",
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

            await SendWeather(chatId, text, ct);
        }

        private async Task HandlePhoto(ITelegramBotClient bot, Message message, CancellationToken ct)
        {
            try
            {
                Debug.WriteLine("=== PHOTO FLOW START ===");

                // Берём самое большое фото
                var fileId = message.Photo!.Last().FileId;
                Debug.WriteLine($"Telegram fileId: {fileId}");

                // Получаем путь к файлу
                var tgFile = await bot.GetFile(fileId, ct);
                Debug.WriteLine($"Telegram filePath: {tgFile.FilePath}");

                if (string.IsNullOrWhiteSpace(tgFile.FilePath))
                    throw new InvalidOperationException("tgFile.FilePath is empty (Telegram did not return file path).");

                // Скачиваем по FilePath (НЕ по fileId!)
                await using var stream = new MemoryStream();
                await bot.DownloadFile(tgFile.FilePath, stream, ct);
                stream.Position = 0;

                Debug.WriteLine($"Downloaded bytes: {stream.Length}");
                if (stream.Length == 0)
                    throw new InvalidOperationException("Downloaded file is empty (0 bytes).");

                const string bucket = "telebot";

                // Проверяем bucket
                var exists = await _minioClient.BucketExistsAsync(
                    new BucketExistsArgs().WithBucket(bucket),
                    ct);

                Debug.WriteLine($"Bucket '{bucket}' exists: {exists}");

                if (!exists)
                {
                    Debug.WriteLine($"Creating bucket '{bucket}'...");
                    await _minioClient.MakeBucketAsync(new MakeBucketArgs().WithBucket(bucket), ct);
                    Debug.WriteLine("Bucket created.");
                }

                // Загружаем в MinIO
                var objectName = $"{Guid.NewGuid()}.jpg";
                Debug.WriteLine($"Uploading object: {objectName}");

                var putObjectArgs = new PutObjectArgs()
                    .WithBucket(bucket)
                    .WithObject(objectName)
                    .WithContentType("image/jpeg")
                    .WithStreamData(stream)
                    .WithObjectSize(stream.Length);

                await _minioClient.PutObjectAsync(putObjectArgs, ct);

                Debug.WriteLine("✅ PutObjectAsync OK");
                Debug.WriteLine("=== PHOTO FLOW END ===");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("❌ PHOTO UPLOAD FAILED");
                Debug.WriteLine(ex.ToString());

                // Чтобы Visual Studio показала точку падения и стек:
                throw;
            }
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
            var nextLines = BuildNextHours(forecast, 6);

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
            var tIndex = iso.IndexOf('T');
            if (tIndex >= 0 && iso.Length >= tIndex + 6)
                return iso.Substring(tIndex + 1, 5);
            return iso;
        }

        private Task HandleErrorAsync(ITelegramBotClient bot, Exception ex, CancellationToken ct)
        {
            Console.WriteLine("BOT ERROR:");
            Console.WriteLine(ex.ToString());
            Debug.WriteLine(ex.ToString());
            return Task.CompletedTask;
        }
    }
}
