using IgorBirthDayBot;
using System.IO;
using System.Text.Json;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using DotNetEnv;

// Поднимаемся из папки сборки в корень проекта
string envPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".env");
envPath = Path.GetFullPath(envPath);

Console.WriteLine($"Загружаем .env из: {envPath}");
Console.WriteLine($"Файл существует: {File.Exists(envPath)}");

Env.Load(envPath);

// Читаем переменные окружения
var botToken = Environment.GetEnvironmentVariable("BOT_TOKEN") ?? throw new Exception("BOT_TOKEN не найден");
var yandexFolderId = Environment.GetEnvironmentVariable("YANDEX_FOLDER_ID") ?? throw new Exception("YANDEX_FOLDER_ID не найден");
var yandexApiKey = Environment.GetEnvironmentVariable("YANDEX_API_KEY") ?? throw new Exception("YANDEX_API_KEY не найден");

Console.WriteLine("=== Загруженные секреты ====");
Console.WriteLine($"BOT_TOKEN: {botToken.Substring(0, 5)}...");
Console.WriteLine($"YANDEX_FOLDER_ID: {yandexFolderId}");
Console.WriteLine($"YANDEX_API_KEY: {yandexApiKey.Substring(0, 5)}...");
Console.WriteLine("==================================");

// Используем конструктор без контекста (локально)
var service = new ServiceBot(
    botToken,
    Path.Combine(AppContext.BaseDirectory, "dataIgor.json"),
    yandexFolderId,
    yandexApiKey
);

await service.StartAsync();
