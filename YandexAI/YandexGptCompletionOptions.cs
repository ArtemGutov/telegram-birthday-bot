using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace IgorBirthDayBot.YandexAI
{
    public class YandexGptCompletionOptions
    {
        [JsonPropertyName("stream")]
        public bool Stream { get; set; } = false;

        [JsonPropertyName("temperature")]
        public double Temperature { get; set; } = 0.6;

        [JsonPropertyName("maxTokens")]
        public int MaxTokens { get; set; } = 1000;
    }
}
