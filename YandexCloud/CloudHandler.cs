using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IgorBirthDayBot;
using Telegram.Bot.Types;

namespace IgorBirthDayBot.YandexCloud
{
    public class CloudHandler
    {
        private static ServiceBot? _bot;
        private static readonly object _lock = new();

        public async Task<Response> FunctionHandler(Dictionary<string, object> request)
        {
            try
            {
                Console.WriteLine("🚀 Функция запущена");
                Console.WriteLine($"📊 Структура запроса: {string.Join(", ", request.Keys)}");

                // Извлекаем тело запроса
                string? body = request.TryGetValue("body", out var bodyObj) ? bodyObj?.ToString() : null;
                bool isBase64 = request.TryGetValue("isBase64Encoded", out var base64Obj) &&
                                base64Obj?.ToString() == "true";

                // Декодируем base64 если нужно
                if (isBase64 && !string.IsNullOrEmpty(body))
                {
                    var data = Convert.FromBase64String(body);
                    body = Encoding.UTF8.GetString(data);
                    Console.WriteLine("🔓 Декодировано из base64");
                }

                if (string.IsNullOrEmpty(body))
                {
                    Console.WriteLine("❌ Пустое тело запроса");
                    return new Response
                    {
                        StatusCode = 400,
                        Body = "Empty body",
                        Headers = new Dictionary<string, string> { { "Content-Type", "text/plain" } }
                    };
                }

                Console.WriteLine($"📥 Получено тело ({body.Length} байт): {Truncate(body, 150)}");

                // Десериализуем как объект Update от Telegram с игнорированием регистра
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var update = JsonSerializer.Deserialize<Update>(body, options);
                if (update == null || update.Id == 0)
                {
                    Console.WriteLine("❌ Не удалось распарсить Update");
                    return new Response
                    {
                        StatusCode = 400,
                        Body = "Invalid update",
                        Headers = new Dictionary<string, string> { { "Content-Type", "text/plain" } }
                    };
                }

                Console.WriteLine($"✅ Update ID: {update.Id}, Type: {update.Type}");

                // Инициализируем бота (один раз)
                if (_bot == null)
                {
                    lock (_lock)
                    {
                        if (_bot == null)
                        {
                            var botToken = Environment.GetEnvironmentVariable("BOT_TOKEN") ?? "";
                            var yandexApiKey = Environment.GetEnvironmentVariable("YANDEX_API_KEY") ?? "";
                            var yandexFolderId = Environment.GetEnvironmentVariable("YANDEX_FOLDER_ID") ?? "";
                            var jsonPath = "/function/code/dataIgor.json";

                            Console.WriteLine("🔧 Инициализация бота...");
                            _bot = new ServiceBot(botToken, jsonPath, yandexFolderId, yandexApiKey);
                        }
                    }
                }

                // ВАЖНО: Создаем CancellationToken с таймаутом
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));

                // Обрабатываем апдейт
                await _bot.HandleUpdateAsync(_bot.BotClient, update, cts.Token);

                return new Response
                {
                    StatusCode = 200,
                    Body = "OK",
                    Headers = new Dictionary<string, string> { { "Content-Type", "text/plain" } }
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Ошибка: {ex.Message}");
                Console.WriteLine($"   Stack: {ex.StackTrace}");
                return new Response
                {
                    StatusCode = 500,
                    Body = $"Error: {ex.Message}",
                    Headers = new Dictionary<string, string> { { "Content-Type", "text/plain" } }
                };
            }
        }

        private string Truncate(string text, int maxLength)
        {
            return text.Length <= maxLength ? text : text.Substring(0, maxLength) + "...";
        }
    }


    public class Response
    {
        public int StatusCode { get; set; }
        public string Body { get; set; } = "";
        public Dictionary<string, string> Headers { get; set; } = new();
        public bool IsBase64Encoded { get; set; }
    }

}

