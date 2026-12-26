using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cylon.Application.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Knowledge;

public sealed class OllamaKnowledgeEmbeddingService : IKnowledgeEmbeddingService
{
    private readonly HttpClient _httpClient;
    private readonly Uri _endpoint;
    private readonly string _model;

    public OllamaKnowledgeEmbeddingService(HttpClient httpClient, Uri endpoint, string model)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ValidateEndpoint(endpoint, model);
        _httpClient = httpClient;
        _endpoint = endpoint;
        _model = model;
    }

    public string Model => _model;

    public async Task<Result<float[]>> EmbedAsync(
        string text,
        KnowledgeEmbeddingPurpose purpose,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Error.Validation("Knowledge embedding text is required.")
                .ToFailureResult<float[]>();
        if (!Enum.IsDefined(purpose))
            return Error.Validation("Knowledge embedding purpose is invalid.")
                .ToFailureResult<float[]>();

        var prefix = purpose == KnowledgeEmbeddingPurpose.Document ? "search_document: " : "search_query: ";
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                new Uri(_endpoint, "api/embed"),
                new EmbedRequest(_model, [prefix + text], Truncate: false),
                cancellationToken);
            if (!response.IsSuccessStatusCode)
                return Error.System($"The local embedding model returned HTTP {(int)response.StatusCode}.")
                    .ToFailureResult<float[]>();

            var result = await response.Content.ReadFromJsonAsync<EmbedResponse>(
                cancellationToken: cancellationToken);
            var vector = result?.Embeddings is { Length: 1 } embeddings ? embeddings[0] : null;
            if (vector is null
                || vector.Length == 0
                || vector.Any(value => !float.IsFinite(value))
                || vector.All(value => value == 0f))
                return Error.System("The local embedding model returned an invalid vector.")
                    .ToFailureResult<float[]>();
            return vector.ToResult();
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Error.System("The local embedding model timed out.")
                .ToFailureResult<float[]>();
        }
        catch (HttpRequestException)
        {
            return Error.System("The local embedding model is unavailable.")
                .ToFailureResult<float[]>();
        }
        catch (JsonException)
        {
            return Error.System("The local embedding model returned invalid JSON.")
                .ToFailureResult<float[]>();
        }
    }

    private static void ValidateEndpoint(Uri endpoint, string model)
    {
        if (endpoint is null
            || !endpoint.IsAbsoluteUri
            || endpoint.Scheme != Uri.UriSchemeHttp
            || !endpoint.IsLoopback
            || !string.IsNullOrWhiteSpace(endpoint.UserInfo)
            || endpoint.AbsolutePath != "/"
            || !string.IsNullOrWhiteSpace(endpoint.Query)
            || !string.IsNullOrWhiteSpace(endpoint.Fragment))
            throw new ArgumentException("The embedding endpoint must be a local HTTP loopback address.", nameof(endpoint));
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
    }

    private sealed record EmbedRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] string[] Input,
        [property: JsonPropertyName("truncate")] bool Truncate);

    private sealed record EmbedResponse(
        [property: JsonPropertyName("embeddings")] float[][]? Embeddings);
}
