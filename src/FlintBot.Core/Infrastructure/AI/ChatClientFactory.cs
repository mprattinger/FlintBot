using Azure;
using Azure.AI.OpenAI;
using Azure.Identity;
using FlintBot.Core.Infrastructure.Configurations;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.AI;

public static class ChatClientFactory
{
    public static IChatClient CreateAzure(AzureOpenAIOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Endpoint) || string.IsNullOrWhiteSpace(options.Deployment))
            throw new InvalidOperationException(
                $"'{AzureOpenAIOptions.Section}:Endpoint' und ':Deployment' müssen gesetzt sein.");

        var endpoint = new Uri(options.Endpoint);

        AzureOpenAIClient client = string.IsNullOrWhiteSpace(options.ApiKey)
            ? new AzureOpenAIClient(endpoint, new DefaultAzureCredential())
            : new AzureOpenAIClient(endpoint, new AzureKeyCredential(options.ApiKey));

        // OpenAI-SDK-ChatClient -> neutrale IChatClient-Abstraktion
        return client.GetChatClient(options.Deployment).AsIChatClient()
            .AsBuilder()
            // GPT-6 Luna denkt per Default nach (Reasoning). Über /chat/completions sind Tools
            // aber nur ohne Reasoning erlaubt -> explizit abschalten, sofern der Aufrufer nichts setzt.
            .ConfigureOptions(o => o.Reasoning ??= new ReasoningOptions { Effort = ReasoningEffort.None })
            .Build();
    }
}
