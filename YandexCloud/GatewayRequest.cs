using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace IgorBirthDayBot.YandexCloud
{
    // Улучшенная модель для API Gateway
    public class GatewayRequest
    {
        public string? Body { get; set; }
        public bool IsBase64Encoded { get; set; } // Критично для Yandex Cloud!
        public Dictionary<string, string>? Headers { get; set; }
        public string? HttpMethod { get; set; }
        public string? Path { get; set; }
        // Доп. поля можно добавить при необходимости
    }
}
