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
        public TelegramBotClient BotClient => _bot;
        private readonly AppData _appData;          
        /// <summary>
        /// Это словарь: ключ — chatId, значение — MessageId последнего сообщения бота в этом чате.
        /// </summary>
        private readonly Dictionary<long, int> _lastMessageId = new(); // поле для запоминания последнего сообщения и его последюущего редактирования под новое
        private readonly string? _yandexFolderId;
        private readonly string? _yandexApiKey;
        private readonly HttpClient? _yandexHttpClient;
        private readonly Dictionary<long, List<YandexGptMessage>> _chatHistories = new();                
        private readonly TelegramBotClient _bot;        

        public ServiceBot(string botToken, string jsonDataPath, string yandexFolderId,
                          string yandexApiKey)
        {
            // Сохраняем параметры YandexGPT
            _yandexFolderId = yandexFolderId;
            _yandexApiKey = yandexApiKey;       
           

            // Передаем его в конструктор TelegramBotClient
            _bot = new TelegramBotClient(botToken);

            // Создаем отдельный HttpClient для YandexGPT
            _yandexHttpClient = new HttpClient();
            _yandexHttpClient.DefaultRequestHeaders.Add("Authorization", $"Api-Key {_yandexApiKey}");
            _yandexHttpClient.Timeout = TimeSpan.FromSeconds(30);                      

            // Загружаем данные из JSON файла
            if (!File.Exists(jsonDataPath))
                throw new FileNotFoundException($"Файл {jsonDataPath} не найден!");

            string jsonContent = File.ReadAllText(jsonDataPath, Encoding.UTF8);
            _appData = JsonSerializer.Deserialize<AppData>(jsonContent)
                ?? throw new InvalidOperationException("Не удалось прочитать data.json");
            
            // Определяем корень в зависимости от среды
            string projectRoot;
            if (Directory.Exists("/function/code"))
            {
                projectRoot = "/function/code";
                Console.WriteLine("✅ Работаем в облаке Yandex");
            }
            else
            {
                projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
                Console.WriteLine("✅ Работаем локально");
            }
                        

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
                        systemMessage = "Ты - интеллектуальный помощник. Сегодня у моего друга день рождения! " +
                                        "Правила работы:\n" +
                                        "1. ВНИМАТЕЛЬНО читай вопрос пользователя и отвечай на него по существу.\n" +
                                        "2. Если спрашивают факты (например, 'столица Карелии') - давай точный ответ.\n" +
                                        "3. После ответа на вопрос можешь добавить небольшое поздравление с днём рождения.\n" +
                                        "4. НЕ начинай каждый ответ с приветствия - это раздражает.\n" +
                                        "5. Приветствуй только если пользователь сам поздоровался.\n" +
                                        "6. Используй эмодзи умеренно, только для настроения.";
                    }
                    else
                    {
                        // Обычный день - просто дружелюбный помощник
                        systemMessage = "Ты - интеллектуальный помощник. Твои правила:\n" +
                                        "1. ВНИМАТЕЛЬНО читай сообщение пользователя и отвечай ТОЛЬКО на заданный вопрос.\n" +
                                        "2. Если пользователь спрашивает факты (например, 'столица Карелии', 'кто написал войну и мир') - дай точный ответ сразу.\n" +
                                        "3. НЕ НАЧИНАЙ с приветствия в каждом ответе - это раздражает.\n" +
                                        "4. Приветствуй только если пользователь сам поздоровался.\n" +
                                        "5. Будь полезным, кратким и по делу.\n" +
                                        "6. Эмодзи используй редко, только для выражения эмоций, но не в ущерб содержанию.";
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
            Console.WriteLine(">>> HandleUpdateAsync STARTED");

            var updateType = update.Message != null ? "Message" :
                 update.CallbackQuery != null ? "CallbackQuery" :
                 "Unknown";

            Console.WriteLine($"📨 Получен update ID: {update.Id}, Type: {updateType}");

            // Обработка текстовых сообщений
            if (update.Message != null && update.Message?.Text != null)
            {
                var chatId = update.Message.Chat.Id;
                var text = update.Message.Text;

                Console.WriteLine($"🔍 Проверка доступа для chatId {chatId}");
                // Проверка доступа
                if (!_appData.AllowedUsers.Contains(chatId) || _appData.AllowedUsers == null)
                {
                    await _bot.SendMessage(chatId, "Извините, этот бот только для именинника и его друзей 🎂");
                    return;
                }
                Console.WriteLine("✅ Доступ разрешён");
                
                // Обработка команды /start
                if (text.Trim() == "/start" || text.Trim() == "start" || text.Trim() == "пуск")
                {
                    await SendWelcomeMessage(chatId);
                    return; // добавляем return чтобы не продолжалась обработка
                }

                // Унифицированная проверка с нормализацией текста
                var normalizedText = text.Trim();

                if (normalizedText == "🎂 Почему ты крут")
                {
                    await ShowReasonsMenu(botClient, chatId);
                }
                else if (normalizedText == "📸 Фото")
                {
                    await ShowPhotosMenu(botClient, chatId);
                }
                else if (normalizedText == "🎵 Музычка")  // ← Кириллическая "М"!
                {
                    await ShowMusicMenu(botClient, chatId);
                }
                else if (normalizedText == "🎬 Видео")
                {
                    await ShowVideosMenu(botClient, chatId);
                }
                else if (normalizedText == "← Назад")
                {
                    await SendMainMenu(botClient, chatId);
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
            else if (update.CallbackQuery != null && update.CallbackQuery.Data != null)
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

                // Если это команда старт из callback (кнопка "Запустить")
                if (data == "/start" || data == "start" || data == "пуск")
                {
                    await SendWelcomeMessage(chatId);
                    return;
                }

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
            }
        }

        private async Task SendWelcomeMessage(long chatId)
        {
            try
            {
                Console.WriteLine($"🎉 Отправка приветствия пользователю {chatId}");

                // 1. Отправляем фото с поздравлением ИЗ ОБЛАЧНОГО ХРАНИЛИЩА
                Console.WriteLine("🔍 Загрузка welcome фото из Storage...");
                var welcomeImageStream = await GetFileFromLocal("welcome.jpg");

                if (welcomeImageStream != null)
                {
                    await using (welcomeImageStream)
                    {
                        await _bot.SendPhoto(
                            chatId,
                            photo: new InputFileStream(welcomeImageStream, "welcome.jpg"),
                            caption: "🎉 С Днём Рождения, дружище Игорь! 🎂\r\n " +
                            "Будь собой, чаще улыбайся и наслаждайся жизнью!!!\r\n🚁🚁🚁🚁🚁🚁🚁🚁🚁🚁🚁🚁🚁🚁🚁🚁🚁🚁"

                        );
                        Console.WriteLine("✅ Welcome фото отправлено");
                    }
                }
                else
                {
                    Console.WriteLine("⚠️ Welcome фото не найдено, отправляю только текст");
                    await _bot.SendMessage(chatId, "🎉 С Днём Рождения, Игорь! 🎂");
                }

                // 2. Отправляем голосовое приветствие ИЗ ОБЛАЧНОГО ХРАНИЛИЩА
                Console.WriteLine("🔍 Загрузка welcome аудио из Storage...");
                var welcomeAudioStream = await GetFileFromLocal("audio_welcome.ogg");

                if (welcomeAudioStream != null)
                {
                    await using (welcomeAudioStream)
                    {
                        await _bot.SendVoice(
                            chatId,
                            voice: new InputFileStream(welcomeAudioStream, "audio_welcome.ogg"),
                            caption: "🎤 Послушай поздравление!"
                        );
                        Console.WriteLine("✅ Welcome аудио отправлено");
                    }
                }
                else
                {
                    Console.WriteLine("⚠️ Welcome аудио не найдено");
                }

                // 3. Отправляем главное меню
                await SendMainMenu(_bot, chatId);

                Console.WriteLine("✅ Приветствие полностью отправлено");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"   Stack: {ex.StackTrace}");

                // В случае ошибки отправляем просто текст и меню
                await _bot.SendMessage(chatId, "🎉 С Днём Рождения! 🎂");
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
            Console.WriteLine($"\n🔍 ===== ПОИСК ПРИЧИНЫ {reasonId} =====");

            // Ищем причину в данных
            var reason = _appData.Reasons.FirstOrDefault(r => r.Id == reasonId);

            if (reason == null)
            {
                Console.WriteLine($"❌ Причина с ID {reasonId} не найдена");
                await botClient.SendMessage(chatId, "Причина не найдена 😢");
                return;
            }

            Console.WriteLine($"✅ Причина найдена: {reason.ButtonText}");
            Console.WriteLine($"   - ImageFilename: {reason.ImageFilename ?? "null"}");

            // Проверяем, есть ли картинка
            if (string.IsNullOrEmpty(reason.ImageFilename))
            {
                Console.WriteLine($"ℹ️ У причины нет картинки, отправляем только текст");
                await botClient.SendMessage(chatId, reason.Message);
                return;
            }

            // Загружаем фото - передаем просто имя файла
            var stream = await GetFileFromLocal(reason.ImageFilename);

            if (stream != null)
            {
                try
                {
                    await using (stream)
                    {
                        await botClient.SendPhoto(
                            chatId,
                            new InputFileStream(stream, reason.ImageFilename),
                            caption: reason.Message
                        );
                    }
                    Console.WriteLine($"✅ Фото для причины {reasonId} успешно отправлено");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Ошибка при отправке: {ex.Message}");
                    await botClient.SendMessage(chatId, "Произошла ошибка при отправке фото");
                }
            }
            else
            {
                Console.WriteLine($"❌ Файл {reason.ImageFilename} не найден в хранилище");

                // Если фото не найдено, отправляем только текст
                await botClient.SendMessage(chatId, reason.Message);
            }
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
            Console.WriteLine($"🎵 Показываем меню музыки для {chatId}");
            Console.WriteLine($"   Найдено треков: {_appData.MusicFiles.Count}");

            foreach (var m in _appData.MusicFiles)
            {
                Console.WriteLine($"      - {m.Caption} -> music_{m.Filename}");
            }

            var buttons = _appData.MusicFiles
                .Select(f => InlineKeyboardButton.WithCallbackData(f.Caption, $"music_{f.Filename}"))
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
                    new KeyboardButton("🎵 Музычка"),  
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
            Console.WriteLine($"🔍 Отправка музыки: {filename}");

            // Ищем файл в данных
            var musicFile = _appData.MusicFiles.FirstOrDefault(f => f.Filename == filename);

            if (musicFile == null)
            {
                Console.WriteLine($"❌ Файл {filename} не найден в MusicFiles");
                Console.WriteLine($"   Доступные файлы в MusicFiles:");
                foreach (var m in _appData.MusicFiles)
                {
                    Console.WriteLine($"      - {m.Filename}");
                }
                await botClient.SendMessage(chatId, $"Музыка не найдена в данных 😢");
                return;
            }

            Console.WriteLine($"✅ Найден в MusicFiles: {musicFile.Title} - {musicFile.Caption}");

            // Получаем файл
            var stream = await GetFileFromLocal(filename);

            if (stream != null)
            {
                try
                {
                    await using (stream)
                    {
                        await botClient.SendAudio(
                            chatId,
                            new InputFileStream(stream, filename),
                            title: musicFile.Title,
                            performer: musicFile.Caption
                        );
                    }
                    Console.WriteLine($"✅ Музыка {filename} отправлена");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Ошибка при отправке: {ex.Message}");
                }
            }
            else
            {
                Console.WriteLine($"❌ Файл {filename} не найден в хранилище");

                // Покажем, какие файлы есть в корне
                string functionPath = "/function/code";
                var files = Directory.GetFiles(functionPath, "*.mp3");
                Console.WriteLine($"   Доступные MP3 в корне:");
                foreach (var f in files)
                {
                    Console.WriteLine($"      {Path.GetFileName(f)}");
                }
            }
        }

        private async Task SendSinglePhoto(ITelegramBotClient botClient, long chatId, string filename)
        {
            Console.WriteLine($"🔍 Отправка фото: {filename}");

            // Ищем файл в данных
            var photoFile = _appData.PhotoFiles.FirstOrDefault(f => f.Filename == filename);

            if (photoFile == null)
            {
                Console.WriteLine($"❌ Файл {filename} не найден в PhotoFiles");
                await botClient.SendMessage(chatId, $"Фото не найдено в данных 😢");
                return;
            }

            // Получаем файл
            var stream = await GetFileFromLocal(filename);

            if (stream != null)
            {
                try
                {
                    await using (stream)
                    {
                        await botClient.SendPhoto(
                            chatId,
                            new InputFileStream(stream, filename),
                            caption: photoFile.Title  
                        );
                    }
                    Console.WriteLine($"✅ Фото {filename} отправлено с подписью: {photoFile.Caption}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Ошибка при отправке: {ex.Message}");
                    await botClient.SendMessage(chatId, $"Не удалось отправить фото. Попробуйте позже.");
                }
            }
            else
            {
                Console.WriteLine($"❌ Фото {filename} не найдено в хранилище");
                await botClient.SendMessage(chatId, $"Фото {filename} не найдено в хранилище 😢");
            }
        }

        private async Task SendSingleVideo(ITelegramBotClient botClient, long chatId, string filename)
        {
            Console.WriteLine($"🔍 Отправка видео: {filename}");

            // Ищем файл в данных
            var videoFile = _appData.VideoFiles.FirstOrDefault(f => f.Filename == filename);

            if (videoFile == null)
            {
                Console.WriteLine($"❌ Файл {filename} не найден в VideoFiles");
                await botClient.SendMessage(chatId, $"Видео не найдено в данных 😢");
                return;
            }

            Console.WriteLine($"✅ Найден в VideoFiles: {videoFile.Title} - {videoFile.Caption}");

            // Получаем файл
            var stream = await GetFileFromLocal(filename);

            if (stream != null)
            {
                try
                {
                    await using (stream)
                    {
                        await botClient.SendVideo(
                            chatId,
                            new InputFileStream(stream, filename),
                            caption: videoFile.Caption,
                            supportsStreaming: true  // Важно для видео!
                        );
                    }
                    Console.WriteLine($"✅ Видео {filename} отправлено с подписью: {videoFile.Caption}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Ошибка при отправке видео: {ex.Message}");
                    Console.WriteLine($"   Stack: {ex.StackTrace}");
                    await botClient.SendMessage(chatId, $"Не удалось отправить видео. Ошибка: {ex.Message}");
                }
            }
            else
            {
                Console.WriteLine($"❌ Видео {filename} не найдено в хранилище");

                // Покажем, какие видео есть в корне
                string functionPath = "/function/code";
                var files = Directory.GetFiles(functionPath, "*.mp4");
                Console.WriteLine($"   Доступные MP4 в корне:");
                foreach (var f in files)
                {
                    Console.WriteLine($"      {Path.GetFileName(f)}");
                }
            }
        }

        private async Task<Stream?> GetFileFromLocal(string fileName)
        {
            try
            {
                string functionPath = "/function/code";
                string name = Path.GetFileName(fileName);
                
                string filePath = Path.Combine(functionPath, name);

                if (File.Exists(filePath))
                {
                    Console.WriteLine($"✅ НАЙДЕН: {filePath}");
                    return File.OpenRead(filePath);
                }
                Console.WriteLine($"❌ Файл {name} не найден в {functionPath}");
                return null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Ошибка: {ex.Message}");
                return null;
            }
        }
    }
}