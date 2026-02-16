using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace IgorBirthDayBot.YandexAI
{
    public class YandexGptResponse
    {
        [JsonPropertyName("result")]
        public YandexGptResult Result { get; set; } = new();
    }

    public class YandexGptResult
    {
        [JsonPropertyName("alternatives")]
        public List<YandexGptAlternative> Alternatives { get; set; } = new();
    }

    public class YandexGptAlternative
    {
        [JsonPropertyName("message")]
        public YandexGptMessage Message { get; set; } = new();

        [JsonPropertyName("status")]
        public string Status { get; set; } = string.Empty;
    }
}
