using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace IgorBirthDayBot.YandexCloud
{
    public class CloudHandler
    {
        private static ServiceBot? _bot;
        private static TelegramBotClient? _botClient;
        private static readonly object _lock = new object();        
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };

        // Метод должен называться FunctionHandler (можно другое, но укажем в точке входа)
        public async Task<Stream> FunctionHandler(Stream inputStream)
        {
            Stopwatch sw = Stopwatch.StartNew();
            string updateId = "N/A";

            try
            {
                Console.WriteLine("🚀 Функция запущена | Время: " + DateTime.UtcNow.ToString("o"));

                // === 1. Чтение и обработка входящего запроса ===
                string rawBody = await ReadRequestBodyAsync(inputStream);
                string updateJson = await ExtractUpdateJsonAsync(rawBody);

                if (string.IsNullOrWhiteSpace(updateJson))
                {
                    Console.WriteLine("❌ Пустое тело запроса после обработки");
                    return CreateResponse(400, "Invalid request body");
                }

                // === 2. Десериализация Update ===
                Update? update;
                try
                {
                    update = JsonSerializer.Deserialize<Update>(updateJson, _jsonOptions);
                    updateId = update?.Id.ToString() ?? "N/A";
                    Console.WriteLine($"📨 Update ID: {updateId} | Тип: {(update?.Message != null ? "Message" : update?.CallbackQuery != null ? "Callback" : "Unknown")}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Ошибка десериализации Update: {ex.Message}");
                    return CreateResponse(400, "Invalid Update format");
                }

                // === 3. Валидация обновления ===
                if (update == null || (update.Message == null && update.CallbackQuery == null && update.InlineQuery == null))
                {
                    Console.WriteLine($"ℹ️ Пропущено обновление ID {updateId}: нет обрабатываемых данных");
                    return CreateResponse(200, "Skipped");
                }

                // === 4. Валидация переменных окружения ===
                var validationError = ValidateEnvironmentVariables(out string botToken, out string yandexFolderId, out string yandexApiKey, out string jsonPath);
                if (validationError != null)
                {
                    Console.WriteLine($"❌ {validationError}");
                    return CreateResponse(500, "Configuration error");
                }

                // === 5. Инициализация компонентов (один раз) ===
                InitializeBot(botToken, jsonPath, yandexFolderId, yandexApiKey);

                // === 6. Обработка обновления ===
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25)); // Запас на сетевые задержки
                await _bot.HandleUpdateAsync(_botClient, update, cts.Token);

                sw.Stop();
                Console.WriteLine($"✅ Обработка завершена | Update ID: {updateId} | Время: {sw.ElapsedMilliseconds}мс");
                return CreateResponse(200, "OK");
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine($"⚠️ Таймаут обработки Update ID {updateId}");
                return CreateResponse(504, "Request timeout");
            }
            catch (Exception ex)
            {
                // Безопасное логирование без раскрытия деталей
                Console.WriteLine($"❌ Критическая ошибка (Update ID: {updateId}): {ex.GetType().Name} | {ex.Message}");
                Console.Error.WriteLine(ex); // Полный стек в stderr
                return CreateResponse(500, "Internal processing error");
            }
        }

        private Stream CreateResponse(int statusCode, string body)
        {
            var response = new
            {
                statusCode,
                body,
                headers = new Dictionary<string, string> { { "Content-Type", "application/json" } },
                isBase64Encoded = false
            };
            return new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, _jsonOptions)));
        }

        private static async Task<string> ReadRequestBodyAsync(Stream inputStream)
        {
            using var reader = new StreamReader(inputStream, Encoding.UTF8);
            return await reader.ReadToEndAsync();
        }

        private static async Task<string> ExtractUpdateJsonAsync(string rawRequest)
        {
            // Сначала пробуем распарсить как GatewayRequest
            try
            {
                var gatewayReq = JsonSerializer.Deserialize<GatewayRequest>(rawRequest, _jsonOptions);
                if (gatewayReq != null && !string.IsNullOrWhiteSpace(gatewayReq.Body))
                {
                    Console.WriteLine($" Gateway request detected | isBase64: {gatewayReq.IsBase64Encoded}");

                    // Декодирование Base64 при необходимости
                    string bodyContent = gatewayReq.IsBase64Encoded
                        ? Encoding.UTF8.GetString(Convert.FromBase64String(gatewayReq.Body))
                        : gatewayReq.Body;

                    return bodyContent;
                }
            }
            catch
            {
                // Игнорируем ошибки — попробуем как прямой Update
            }

            // Если не GatewayRequest — считаем, что это прямой Update
            return rawRequest;
        }

        private static string? ValidateEnvironmentVariables(
            out string botToken,
            out string yandexFolderId,
            out string yandexApiKey,
            out string jsonPath)
        {
            botToken = Environment.GetEnvironmentVariable("BOT_TOKEN") ?? "";
            yandexFolderId = Environment.GetEnvironmentVariable("YANDEX_FOLDER_ID") ?? "";
            yandexApiKey = Environment.GetEnvironmentVariable("YANDEX_API_KEY") ?? "";
            jsonPath = Environment.GetEnvironmentVariable("JSON_PATH") ?? "/function/code/dataIgor.json";

            if (string.IsNullOrWhiteSpace(botToken)) return "BOT_TOKEN не задан";
            if (string.IsNullOrWhiteSpace(yandexFolderId)) return "YANDEX_FOLDER_ID не задан";
            if (string.IsNullOrWhiteSpace(yandexApiKey)) return "YANDEX_API_KEY не задан";
            if (!File.Exists(jsonPath)) return $"Файл данных не найден: {jsonPath}";

            Console.WriteLine($"✅ Конфигурация валидна | JSON: {jsonPath}");
            return null;
        }

        private static void InitializeBot(string botToken, string jsonPath, string folderId, string apiKey)
        {
            if (_bot != null) return;

            lock (_lock)
            {
                if (_bot != null) return;

                // Создаём ОДИН клиент для всех вызовов (потокобезопасен)
                _botClient = new TelegramBotClient(botToken);
                _bot = new ServiceBot(botToken, jsonPath, folderId, apiKey);
                Console.WriteLine("✅ ServiceBot и TelegramBotClient инициализированы");
            }
        }
    }    
}