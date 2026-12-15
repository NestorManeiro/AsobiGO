using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace AsobiGO;

record Turn(string Role, string Content);

/* Envía una pregunta a la IA elegida en config.json y devuelve su texto. */
static class Ai
{
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static Task<string> Ask(AiConfig c, string system, string user) => Ask(c, system, [new Turn("user", user)], true);

    public static Task<string> Ask(AiConfig c, string system, List<Turn> turns, bool json) => c.Proveedor switch
    {
        "ollama" => Ollama(c, system, turns, json),
        "openai" => OpenAi(c, system, turns),
        _ => Claude(c, system, turns),
    };

    // Ollama corta la respuesta cuando el modelo entra en bucle; al repetir la pregunta suele salir bien.
    public static bool CanRetry(Exception ex) => ex is JsonException || ex.Message.Contains("repeat limit");

    static object[] Messages(string system, List<Turn> turns) =>
        [new { role = "system", content = system }, .. turns.Select(t => new { role = t.Role, content = t.Content })];

    /* Carga el modelo de Ollama en la GPU al empezar a jugar, para que la primera pregunta no tarde. */
    public static void Warm(AiConfig c)
    {
        if (c.Proveedor == "ollama")
            _ = Send(c, "/api/generate", new { model = c.Modelo, keep_alive = "30m" }).ContinueWith(t => t.Exception);
    }

    /* Ollama también publica la lista de modelos de OpenAI, bajo /v1. */
    public static async Task<List<string>> Models(AiConfig c)
    {
        var json = await Send(c, c.Proveedor == "ollama" ? "/v1/models" : "/models", null);
        return json.GetProperty("data") is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Select(m => m.GetProperty("id").GetString()!).Order().ToList() : [];
    }

    public static string Describe(Exception ex, AiConfig c) => ex switch
    {
        HttpRequestException { StatusCode: null } when c.Proveedor == "ollama" =>
            T("No encuentro Ollama en {0}. Ábrelo, o instálalo con: winget install Ollama.Ollama", c.Url),
        HttpRequestException { StatusCode: null } => T("No hay respuesta en {0}. Comprueba que el servidor está en marcha.", c.Url),
        TaskCanceledException => T("La IA ha tardado demasiado. Si tienes otro juego abierto, puede estar ocupando la GPU."),
        _ when ex.Message.Contains("repeat limit") => T("La IA se ha quedado repitiendo lo mismo. Vuelve a intentarlo."),
        JsonException => T("La IA no ha respondido en el formato esperado. Prueba otra vez o con otro modelo."),
        _ => T("La IA ha dado un error: {0}", ex.Message),
    };

    static async Task<JsonElement> Send(AiConfig c, string path, object? body)
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, c.Url.TrimEnd('/') + path);
        if (body != null) request.Content = JsonContent.Create(body);
        if (c.Clave != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.Clave);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound && c.Proveedor == "ollama")
            throw new InvalidOperationException(T("falta el modelo. Descárgalo con: ollama pull {0}", c.Modelo));
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{(int)response.StatusCode} {text[..Math.Min(text.Length, 300)]}");
        return JsonDocument.Parse(text).RootElement;
    }

    static async Task<string> Ollama(AiConfig c, string system, List<Turn> turns, bool json)
    {
        var answer = await Send(c, "/api/chat", new
        {
            model = c.Modelo,
            stream = false,
            format = json ? "json" : "",
            keep_alive = "30m",
            options = new { num_predict = 1200, repeat_penalty = 1.15 },
            messages = Messages(system, turns),
        });
        return answer.GetProperty("message").GetProperty("content").GetString() ?? "";
    }

    /* Sin response_format: no todos los servidores compatibles lo aceptan igual. */
    static async Task<string> OpenAi(AiConfig c, string system, List<Turn> turns)
    {
        var json = await Send(c, "/chat/completions", new
        {
            model = c.Modelo,
            messages = Messages(system, turns),
        });
        return json.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
    }

    static async Task<string> Claude(AiConfig c, string system, List<Turn> turns)
    {
        var client = c.Clave != "" ? new AnthropicClient { ApiKey = c.Clave } : new AnthropicClient();
        var request = new MessageCreateParams
        {
            Model = c.Modelo,
            MaxTokens = 4000,
            System = system,
            Messages = turns.Select(t => t.Role == "user" ? (BetaMessageParam)new BetaUserMessageParam { Content = t.Content } : new BetaAssistantMessageParam { Content = t.Content }).ToList(),
        };
        if (c.Modelo == "claude-opus-5-5")
            request = request with
            {
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
                OutputConfig = new BetaOutputConfig { Effort = Effort.Low },
            };
        var response = await client.Beta.Messages.Create(request);
        if (response.StopReason == "refusal") throw new InvalidOperationException(T("Claude no ha querido responder."));
        return string.Concat(response.Content.Select(b => b.TryPickText(out var t) ? t.Text : ""));
    }
}