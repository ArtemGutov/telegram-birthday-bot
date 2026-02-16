using IgorBirthDayBot.YandexAI;
using System.IO;
using System.Text;
using System.Text.Json;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using static System.Net.Mime.MediaTypeNames;
using static System.Runtime.InteropServices.JavaScript.JSType;
using System.Text.Json.Serialization;

namespace IgorBirthDayBot
{
    public class ServiceBot
    {
        private readonly TelegramBotClient _bot;
        private readonly AppData _appData;
        private readonly string _mediaBasePath;      // путь к папке Медиа
        private readonly string _reasonsImagePath;   // путь к папке Фото с причинами  
        /// <summary>
        /// Это словарь: ключ — chatId, значение — MessageId последнего сообщения бота в этом чате.
        /// </summary>
        private readonly Dictionary<long, int> _lastMessageId = new(); // поле для запоминания последнего сообщения и его последюущего редактирования под новое
        private readonly string? _yandexFolderId;
        private readonly string? _yandexApiKey;
        private readonly HttpClient? _yandexHttpClient;
        private readonly Dictionary<long, List<YandexGptMessage>> _chatHistories = new();

        public ServiceBot(string botToken, string jsonDataPath, string yandexFolderId, string yandexApiKey)
        {
            // Сохраняем параметры YandexGPT
            _yandexFolderId = yandexFolderId;
            _yandexApiKey = yandexApiKey;

            // Создаем HttpClient с большим таймаутом
            var httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(5)  // 5 минут на загрузку медиа
            };

            // Передаем его в конструктор TelegramBotClient
            _bot = new TelegramBotClient(botToken, httpClient);

            // Создаем отдельный HttpClient для YandexGPT
            _yandexHttpClient = new HttpClient();
            _yandexHttpClient.DefaultRequestHeaders.Add("Authorization", $"Api-Key {_yandexApiKey}");
            _yandexHttpClient.Timeout = TimeSpan.FromSeconds(30); // таймаут для YandexGPT

            if (!File.Exists(jsonDataPath))
                throw new FileNotFoundException($"Файл {jsonDataPath} не найден!");

            string jsonContent = File.ReadAllText(jsonDataPath);

            _appData = JsonSerializer.Deserialize<AppData>(jsonContent)
                ?? throw new InvalidOperationException("Не удалось прочитать data.json");

            // Путь к корню проекта (поднимаемся из bin/Debug/net8.0/)
            string projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));

            // Основная папка с медиафайлами
            _mediaBasePath = Path.Combine(projectRoot, "Медиа");

            // Папка с картинками для причин
            _reasonsImagePath = Path.Combine(projectRoot, "Медиа", "Фото с причинами");

            Console.WriteLine($"Путь к медиа: {_mediaBasePath}");
            Console.WriteLine($"Путь к причинам: {_reasonsImagePath}");
            Console.WriteLine($"Папка медиа существует: {Directory.Exists(_mediaBasePath)}");
            Console.WriteLine($"Папка причин существует: {Directory.Exists(_reasonsImagePath)}");

            Console.WriteLine($"Пользователи, которые имеют доступ - {_appData.AllowedUsers.Count}:");
            foreach (var id in _appData.AllowedUsers)
            {
                Console.WriteLine($"ID: {id}");
            }
            
        }

        public async Task StartAsync()
        {
            var cts = new CancellationTokenSource();

            // Настройка обработчиков
            _bot.StartReceiving(
                updateHandler: HandleUpdateAsync,
                errorHandler: HandleErrorAsync,
                receiverOptions: new ReceiverOptions
                {
                    AllowedUpdates = Array.Empty<UpdateType>() // Получать все типы апдейтов
                },
                cancellationToken: cts.Token
            );

            Console.WriteLine("Бот запущен! Напиши ему в Telegram.");
            Console.WriteLine("Нажми Enter, чтобы остановить...");

            Console.ReadLine();
            cts.Cancel();
        }

        // вспомогательный метод для отправки/редактирования сообщения
        private async Task EditOrSend(ITelegramBotClient botClient, long chatId, string text, object? replyMarkup = null)
        {
            if (_lastMessageId.TryGetValue(chatId, out int messageId))
            {
                try
                {
                    if (replyMarkup is InlineKeyboardMarkup inlineMarkup)
                    {
                        await botClient.EditMessageText(chatId, messageId, text, replyMarkup: inlineMarkup);
                        return;
                    }
                    else if (replyMarkup is ReplyKeyboardMarkup)
                    {
                        // Редактирование ReplyKeyboardMarkup невозможно — отправляем новое сообщение
                        // (это нормально, так как клавиатура всё равно остаётся внизу)
                        throw new InvalidOperationException("Редактирование сообщений с ReplyKeyboardMarkup не поддерживается");
                    }
                    else if (replyMarkup == null)
                    {
                        await botClient.EditMessageText(chatId, messageId, text);
                        return;
                    }
                    else
                    {
                        throw new InvalidOperationException("Неизвестный тип разметки");
                    }
                }
                catch
                {
                    // Если редактирование не удалось — отправим новое
                }
            }

            var sentMessage = await botClient.SendMessage(chatId, text, replyMarkup: replyMarkup as ReplyMarkup);
            _lastMessageId[chatId] = sentMessage.MessageId;
        }

        private async Task<string> GetYandexGPTResponse(long chatId, string userMessage)
        {
            try
            {
                // Инициализация истории чата для пользователя
                if (!_chatHistories.ContainsKey(chatId))
                {
                    // Проверяем, сегодня 22 февраля?
                    bool isBirthdayToday = DateTime.Now.Month == 2 && DateTime.Now.Day == 22;

                    string systemMessage;

                    if (isBirthdayToday)
                    {
                        // Сегодня день рождения - добавляем поздравления
                        systemMessage = "Сегодня у моего друга день рождения! Ты дружелюбный помощник. " +
                                       "Отвечай с особой теплотой, добавляй поздравления в ответах. " +
                                       "Используй эмодзи, будь душевным и праздничным.";
                    }
                    else
                    {
                        // Обычный день - просто дружелюбный помощник
                        systemMessage = "Ты дружелюбный помощник и друг. Отвечай кратко, с юмором и теплотой. " +
                                       "Будь душевным, используй эмодзи.";
                    }

                    _chatHistories[chatId] = new List<YandexGptMessage>
                    {
                        new YandexGptMessage
                        {
                            Role = "system",
                            Text = systemMessage
                        }
                    };
                }

                // Добавляем сообщение пользователя в историю
                _chatHistories[chatId].Add(new YandexGptMessage
                {
                    Role = "user",
                    Text = userMessage
                });

                // Ограничиваем историю последними 10 сообщениями
                if (_chatHistories[chatId].Count > 10)
                {
                    // Сохраняем системное сообщение
                    var systemMessage = _chatHistories[chatId].First(m => m.Role == "system");

                    // Берём последние 9 сообщений (без системного)
                    var recentMessages = _chatHistories[chatId]
                        .Where(m => m.Role != "system")
                        .TakeLast(9)
                        .ToList();

                    // Собираем новую историю
                    _chatHistories[chatId] = new List<YandexGptMessage> { systemMessage };
                    _chatHistories[chatId].AddRange(recentMessages);
                }

                // Формируем запрос к YandexGPT
                var request = new YandexGptRequest
                {
                    ModelUri = $"gpt://{_yandexFolderId}/yandexgpt-lite",
                    CompletionOptions = new YandexGptCompletionOptions
                    {
                        Temperature = 0.7,
                        MaxTokens = 1000
                    },
                    Messages = _chatHistories[chatId]
                };

                // Отправляем запрос
                var jsonRequest = JsonSerializer.Serialize(request);
                var content = new StringContent(jsonRequest, Encoding.UTF8, "application/json");

                Console.WriteLine($"📤 Отправка запроса к YandexGPT...");
                var response = await _yandexHttpClient.PostAsync(
                    "https://llm.api.cloud.yandex.net/foundationModels/v1/completion",
                    content
                );

                if (!response.IsSuccessStatusCode)
                {
                    var errorText = await response.Content.ReadAsStringAsync();
                    Console.WriteLine($"❌ Ошибка YandexGPT: {response.StatusCode} - {errorText}");
                    return "Извини, нейросеть временно недоступна. Попробуй позже.";
                }

                var jsonResponse = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<YandexGptResponse>(jsonResponse);

                var aiMessage = result?.Result?.Alternatives?.FirstOrDefault()?.Message;

                if (aiMessage != null)
                {
                    // Сохраняем ответ ассистента в историю
                    _chatHistories[chatId].Add(aiMessage);
                    return aiMessage.Text;
                }

                return "Не удалось получить ответ от нейросети.";
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Ошибка YandexGPT: {ex.Message}");
                return "Произошла ошибка при обращении к нейросети.";
            }
        }

        public async Task HandleUpdateAsync(ITelegramBotClient botClient, Update update, CancellationToken cancellationToken)
        {
            // Обработка текстовых сообщений
            if (update.Type == UpdateType.Message && update.Message?.Text != null)
            {
                var chatId = update.Message.Chat.Id;
                var text = update.Message.Text;

                // Проверка доступа
                if (!_appData.AllowedUsers.Contains(chatId) || _appData.AllowedUsers == null)
                {
                    await _bot.SendMessage(chatId, "Извините, этот бот только для именинника и его друзей 🎂");
                    return;
                }

                // Обработка команды /start
                if (text == "/start")
                {
                    await SendWelcomeMessage(chatId);
                    return; // ВАЖНО: добавляем return чтобы не продолжалась обработка
                }

                // Создаем множество с командами меню для быстрой проверки
                var menuCommands = new HashSet<string>
                {
                    "🎂 Почему ты крут",
                    "📸 Фото",
                    "🎵 Любимая музыка",
                    "🎬 Видео",
                    "← Назад"
                };

                // Проверяем, является ли сообщение командой меню
                if (menuCommands.Contains(text))
                {
                    // Обработка команд меню
                    switch (text)
                    {
                        case "🎂 Почему ты крут":
                            await ShowReasonsMenu(botClient, chatId);
                            break;
                        case "📸 Фото":
                            await ShowPhotosMenu(botClient, chatId);
                            break;
                        case "🎵 Любимая музыка":
                            await ShowMusicMenu(botClient, chatId);
                            break;
                        case "🎬 Видео":
                            await ShowVideosMenu(botClient, chatId);
                            break;
                        case "← Назад":
                            await SendMainMenu(botClient, chatId);
                            break;
                    }
                }
                // Проверяем, является ли текст кнопкой из "причин"
                else if (_appData.Reasons.Any(r => r.ButtonText == text))
                {
                    var reason = _appData.Reasons.First(r => r.ButtonText == text);
                    await ShowReason(botClient, chatId, reason.Id);
                }
                // ВСЕ ОСТАЛЬНЫЕ СООБЩЕНИЯ идут в AI!
                else
                {
                    // Отправляем сообщение о начале обработки
                    var thinkingMessage = await _bot.SendMessage(chatId, "🤔 Думаю...");

                    try
                    {
                        // Получаем ответ от YandexGPT
                        var aiResponse = await GetYandexGPTResponse(chatId, text);

                        // Удаляем сообщение "Думаю..."
                        await _bot.DeleteMessage(chatId, thinkingMessage.MessageId);

                        // Отправляем ответ AI
                        await _bot.SendMessage(chatId, aiResponse);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"❌ Ошибка AI: {ex.Message}");
                        await _bot.DeleteMessage(chatId, thinkingMessage.MessageId);
                        await _bot.SendMessage(chatId, "😢 Что-то пошло не так. Попробуй еще раз.");
                    }
                }
            }

            // Обработка Callback-запросов (нажатий на инлайн-кнопки)
            if (update.Type == UpdateType.CallbackQuery && update.CallbackQuery?.Data != null)
            {
                var chatId = update.CallbackQuery.Message.Chat.Id;
                var data = update.CallbackQuery.Data;

                // Проверка доступа
                if (!_appData.AllowedUsers.Contains(chatId))
                {
                    await _bot.AnswerCallbackQuery(update.CallbackQuery.Id, "Доступ запрещён");
                    return;
                }

                // Сразу отвечаем на callback, чтобы кнопка перестала крутиться
                await botClient.AnswerCallbackQuery(update.CallbackQuery.Id);

                // Используем switch expression для более чистой обработки
                switch (data)
                {
                    case "back":
                        await SendMainMenu(botClient, chatId);
                        break;
                    case string s when s.StartsWith("reason_"):
                        await ShowReason(botClient, chatId, s);
                        break;
                    case string s when s.StartsWith("photo_"):
                        var photoFilename = s.Substring(6);
                        await SendSinglePhoto(botClient, chatId, photoFilename);
                        break;
                    case string s when s.StartsWith("music_"):
                        var musicFilename = s.Substring(6);
                        await SendSingleMusic(botClient, chatId, musicFilename);
                        break;
                    case string s when s.StartsWith("video_"):
                        var videoFilename = s.Substring(6);
                        await SendSingleVideo(botClient, chatId, videoFilename);
                        break;
                }
                // ❌ УБРАЛ: лишний вызов AnswerCallbackQuery в конце (было дублирование)
            }
        }

        private async Task SendWelcomeMessage(long chatId)
        {
            try
            {
                // Отправляем фото с поздравлением
                var welcomeImagePath = Path.Combine(AppContext.BaseDirectory, "welcome.jpg");
                if (File.Exists(welcomeImagePath))
                {
                    await using var stream = File.OpenRead(welcomeImagePath);
                    await _bot.SendPhoto(
                        chatId,
                        photo: new InputFileStream(stream, "welcome.jpg"),
                        caption: "С Днём Рождения, друг! 🎉"
                    );
                }

                // Отправляем голосовое приветствие
                var greetingPath = Path.Combine(AppContext.BaseDirectory, "greeting.ogg");
                if (File.Exists(greetingPath))
                {
                    await using var stream = File.OpenRead(greetingPath);
                    await _bot.SendVoice(chatId, InputFile.FromStream(stream, "greeting.ogg"));
                }

                // Отправляем главное меню
                await SendMainMenu(_bot, chatId);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Ошибка отправки приветствия: {ex.Message}");
                await _bot.SendMessage(chatId, "С Днём Рождения! 🎂");
                await SendMainMenu(_bot, chatId);
            }
        }

        private async Task ShowVideosMenu(ITelegramBotClient botClient, long chatId)
        {
            var buttons = _appData.VideoFiles
                .Select(f => InlineKeyboardButton.WithCallbackData(f.Title, $"video_{f.Filename}"))
                .Select(b => new[] { b })
                .ToList();
            buttons.Add(new[] { InlineKeyboardButton.WithCallbackData("← Назад", "back") });

            await EditOrSend(botClient, chatId, "Видео 🎬", new InlineKeyboardMarkup(buttons));
        }

        private async Task ShowReason(ITelegramBotClient botClient, long chatId, string reasonId)
        {
            var reason = _appData.Reasons.FirstOrDefault(r => r.Id == reasonId);

            if (reason == null)
            {
                await botClient.SendMessage(chatId, "Причина не найдена 😢");
                return;
            }

            if (!string.IsNullOrEmpty(reason.ImageFilename))
            {
                var imagePath = Path.Combine(_reasonsImagePath, reason.ImageFilename);
                Console.WriteLine($"Ищу картинку причины: {imagePath}");

                if (File.Exists(imagePath))
                {
                    await using var stream = File.OpenRead(imagePath);
                    await botClient.SendPhoto(
                        chatId,
                        photo: new InputFileStream(stream, reason.ImageFilename),
                        caption: reason.Message
                    );
                    return;  // Отправляем и выходим
                }
            }

            // Если фото нет или файл не найден - отправляем только текст
            await botClient.SendMessage(chatId, reason.Message);
        }

        private async Task ShowPhotosMenu(ITelegramBotClient botClient, long chatId)
        {
            var buttons = _appData.PhotoFiles
                .Select(f => InlineKeyboardButton.WithCallbackData(f.Caption, $"photo_{f.Filename}"))
                .Select(b => new[] { b })
                .ToList();
            buttons.Add(new[] { InlineKeyboardButton.WithCallbackData("← Назад", "back") });

            await EditOrSend(botClient, chatId, "Лучшие моменты на фото 📸", new InlineKeyboardMarkup(buttons));
        }

        private async Task ShowMusicMenu(ITelegramBotClient botClient, long chatId)
        {
            var buttons = _appData.MusicFiles
                .Select(f => InlineKeyboardButton.WithCallbackData(f.Title, $"music_{f.Filename}"))
                .Select(b => new[] { b })
                .ToList();
            buttons.Add(new[] { InlineKeyboardButton.WithCallbackData("← Назад", "back") });

            await EditOrSend(botClient, chatId, "Твоя любимая музыка 🎵", new InlineKeyboardMarkup(buttons));
        }

        private async Task ShowReasonsMenu(ITelegramBotClient botClient, long chatId)
        {
            var reasons = _appData.Reasons;
            var buttonRows = new List<KeyboardButton[]>();

            for (int i = 0; i < reasons.Count; i += 2)
            {
                var row = new List<KeyboardButton>
                {
                    new KeyboardButton(reasons[i].ButtonText)
                };

                if (i + 1 < reasons.Count)
                {
                    row.Add(new KeyboardButton(reasons[i + 1].ButtonText));
                }

                buttonRows.Add(row.ToArray());
            }

            buttonRows.Add(new[] { new KeyboardButton("← Назад") });

            var keyboard = new ReplyKeyboardMarkup(buttonRows.ToArray()) { ResizeKeyboard = true };
            await _bot.SendMessage(chatId, "Почему ты классный друг? Выбери причину 👇", replyMarkup: keyboard);
        }

        private async Task SendMainMenu(ITelegramBotClient botClient, long chatId)
        {
            var keyboard = new ReplyKeyboardMarkup(new[]
            {
                new[]
                {
                    new KeyboardButton("🎂 Почему ты крут"),
                    new KeyboardButton("📸 Фото")
                },
                new[]
                {
                    new KeyboardButton("🎵 Mузычка"),
                    new KeyboardButton("🎬 Видео")
                }                
            })
            { ResizeKeyboard = true };

            await _bot.SendMessage(chatId, "С Днём Рождения! 🎉 Выбери, что хочешь посмотреть:", replyMarkup: keyboard);
        }
        
        private Task HandleErrorAsync(ITelegramBotClient botClient, Exception exception, CancellationToken cancellationToken)
        {
            Console.WriteLine($"❌ Ошибка: {exception.Message}");
            return Task.CompletedTask;
        }
        
        private async Task SendSingleMusic(ITelegramBotClient botClient, long chatId, string filename)
        {
            var filePath = Path.Combine(_mediaBasePath, "Музыка", filename);
            Console.WriteLine($"Ищу музыку: {filePath}");

            if (File.Exists(filePath))
            {
                var musicFile = _appData.MusicFiles.FirstOrDefault(f => f.Filename == filename);
                string title = musicFile?.Title ?? "";

                try
                {
                    await SendWithRetry(async () =>
                    {
                        await using var stream = File.OpenRead(filePath);
                        return await _bot.SendAudio(
                            chatId, 
                            new InputFileStream(stream, filename),
                            performer: "С Днём Рождения!",
                            title: title);
                    });
                }
                catch(Exception ex)
                {
                    Console.WriteLine($"❌ Не удалось отправить {filename} после всех попыток: {ex.Message}");
                    await _bot.SendMessage(chatId, $"Не удалось отправить музыку. Попробуйте позже.");
                }
                
            }
            else
            {
                await _bot.SendMessage(chatId, $"Музыка {filename} не найдена 😢");
            }
        }
        
        private async Task SendSinglePhoto(ITelegramBotClient botClient, long chatId, string filename)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
            string filePath = Path.Combine(projectRoot, "Медиа", "Фото", filename);

            Console.WriteLine($"Ищу фото: {filePath}");

            if (File.Exists(filePath))
            {
                var photoFile = _appData.PhotoFiles.FirstOrDefault(f => f.Filename == filename);
                string title = photoFile?.Title ?? "";

                try
                {
                    // 🔥 ВОТ СЮДА ВСТАВЛЯЕМ RETRY ЛОГИКУ
                    await SendWithRetry(async () => {
                        await using var stream = File.OpenRead(filePath);
                        return await _bot.SendPhoto(
                            chatId,
                            new InputFileStream(stream, filename),
                            caption: title
                        );
                    });

                    Console.WriteLine($"✅ Фото {filename} успешно отправлено");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Не удалось отправить {filename} после всех попыток: {ex.Message}");
                    await _bot.SendMessage(chatId, $"Не удалось отправить фото. Попробуйте позже.");
                }
            }
            else
            {
                await _bot.SendMessage(chatId, $"Фото {filename} не найдено 😢");
            }
        }

        private async Task SendSingleVideo(ITelegramBotClient botClient, long chatId, string filename)
        {
            var filePath = Path.Combine(_mediaBasePath, "Видео", filename);
            Console.WriteLine($"Ищу видео: {filePath}");

            if (File.Exists(filePath))
            {
                var videoFile = _appData.VideoFiles.FirstOrDefault(f => f.Filename == filename);
                string title = videoFile?.Title ?? "";
                try
                {
                    await SendWithRetry(async () =>
                    {
                        await using var stream = File.OpenRead(filePath);
                        return await _bot.SendVideo(
                            chatId, 
                            new InputFileStream(stream, filename), 
                            caption: title);
                    });
                }
                catch(Exception ex)
                {
                    Console.WriteLine($"❌ Не удалось отправить {filename} после всех попыток: {ex.Message}");
                    await _bot.SendMessage(chatId, $"Не удалось отправить видео. Попробуйте позже.");
                }
            }
            else
            {
                await _bot.SendMessage(chatId, $"Видео {filename} не найдено 😢");
            }
        }

        private async Task<T> SendWithRetry<T>(Func<Task<T>> action, int maxRetries = 3)
        {
            int retryCount = 0;
            while (retryCount < maxRetries)
            {
                try
                {
                    return await action();
                }
                catch (Exception ex) when (ex.Message.Contains("timed out") || ex is TaskCanceledException)
                {
                    retryCount++;
                    Console.WriteLine($"⚠️ Попытка {retryCount} из {maxRetries} не удалась: {ex.Message}");

                    if (retryCount == maxRetries)
                        throw;

                    // Ждем перед следующей попыткой (увеличиваем задержку с каждой попыткой)
                    await Task.Delay(1000 * retryCount);
                }
            }

            throw new InvalidOperationException("Не удалось выполнить операцию после всех попыток");
        }

    }
}