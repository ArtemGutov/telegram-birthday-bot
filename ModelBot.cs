using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Text.Json.Serialization;

namespace IgorBirthDayBot
{
    public record ReasonData
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("buttonText")]
        public string ButtonText { get; init; } = string.Empty;

        [JsonPropertyName("message")]
        public string Message { get; init; } = string.Empty;

        [JsonPropertyName("imageFilename")]
        public string ImageFilename { get; init; } = string.Empty;
    }

    public record AppData
    {
        [JsonPropertyName("allowedUsers")]
        public List<long> AllowedUsers { get; init; } = new();

        [JsonPropertyName("reasons")]
        public List<ReasonData> Reasons { get; init; } = new();

        [JsonPropertyName("photoFiles")]
        public List<MediaFile> PhotoFiles { get; init; } = new();

        [JsonPropertyName("musicFiles")]
        public List<MediaFile> MusicFiles { get; init; } = new();

        [JsonPropertyName("videoFiles")]
        public List<MediaFile> VideoFiles { get; init; } = new();
    }

    public record MediaFile
    {
        [JsonPropertyName("filename")]
        public string Filename { get; init; } = string.Empty;

        [JsonPropertyName("caption")]
        public string Caption { get; init; } = string.Empty;

        [JsonPropertyName("title")]
        public string Title { get; init; } = string.Empty;
    }
}
