using System.Text.Json;
using System.Text.Json.Serialization;

namespace JobBoard.Infrastructure.Seeding
{
    // Reads Seeding/demo-data.json, which is compiled INTO this assembly (EmbeddedResource in the
    // .csproj). It ships with the app, so there is no file path to configure locally or on Azure.
    public static class DemoDataLoader
    {
        public const string ResourceName = "JobBoard.DemoData.json";

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            // "Hybrid", "UnderReview"... as text, like the API. Unknown property names are an error,
            // so a typo in the file fails loudly instead of being silently ignored.
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        public static DemoData Load()
        {
            using var stream = typeof(DemoDataLoader).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
            return JsonSerializer.Deserialize<DemoData>(stream, Options)
                ?? throw new InvalidOperationException("demo-data.json is empty.");
        }
    }
}
