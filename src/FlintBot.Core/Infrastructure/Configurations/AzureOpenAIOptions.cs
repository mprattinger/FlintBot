using System;

namespace FlintBot.Core.Infrastructure.Configurations;

public class AzureOpenAIOptions
{
    public const string Section = "Models:Azure";

    public string Endpoint { get; set; } = "";
    public string Deployment { get; set; } = "";
    public string? ApiKey { get; set; }
}
