using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace IgorBirthDayBot.YandexAI
{
    public class YandexGptRequest
    {
        [JsonPropertyName("modelUri")]
        public string ModelUri { get; set; } = string.Empty;

        [JsonPropertyName("completionOptions")]
        public YandexGptCompletionOptions CompletionOptions { get; set; } = new();

        [JsonPropertyName("messages")]
        public List<YandexGptMessage> Messages { get; set; } = new();
    }
}
