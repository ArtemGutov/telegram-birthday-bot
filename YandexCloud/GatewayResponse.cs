using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace IgorBirthDayBot.YandexCloud
{
    // Класс для ответа API Gateway
    public class GatewayResponse
    {
        public int StatusCode { get; set; }
        public string? Body { get; set; }
        public Dictionary<string, string>? Headers { get; set; }
        public bool IsBase64Encoded { get; set; }
    }
}
