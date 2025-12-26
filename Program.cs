using MeteoTelegramApi.Services;
using Telegram.Bot;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHttpClient("forecast", c =>
    c.BaseAddress = new Uri("https://api.open-meteo.com/"));

builder.Services.AddHttpClient("geo", c =>
    c.BaseAddress = new Uri("https://geocoding-api.open-meteo.com/"));

builder.Services.AddSingleton<WeatherService>();

var token = builder.Configuration["Telegram:BotToken"]
            ?? Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN");

if (string.IsNullOrWhiteSpace(token))
    throw new Exception("Telegram:BotToken not found. Check User Secrets.");

builder.Services.AddSingleton<ITelegramBotClient>(new TelegramBotClient(token));
builder.Services.AddHostedService<TelegramBotService>();

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/", () => "API + Telegram bot работает");

app.Run();
