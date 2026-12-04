using Xunit;

namespace Onda.E2E;

/// <summary>
/// xUnit v2 não tem skip dinâmico; o atributo decide no discovery, quando as
/// variáveis de ambiente já estão disponíveis.
/// </summary>
public sealed class LiveKitFactAttribute : FactAttribute
{
    public LiveKitFactAttribute()
    {
        if (!LiveKitTestSettings.IsConfigured)
        {
            Skip = "Defina ONDA_LIVEKIT_URL (e opcionalmente as chaves) para rodar o E2E LiveKit.";
        }
    }
}

public sealed class LoadTestFactAttribute : FactAttribute
{
    public LoadTestFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ONDA_LOAD_URL")) ||
            !int.TryParse(Environment.GetEnvironmentVariable("ONDA_LOAD_CLIENTS"), out var clients) ||
            clients < 1)
        {
            Skip = "Defina ONDA_LOAD_URL e ONDA_LOAD_CLIENTS (>= 1) para rodar o teste de carga.";
        }
    }
}
