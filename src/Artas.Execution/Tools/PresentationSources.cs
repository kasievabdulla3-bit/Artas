using System.Net.Http.Headers;
using System.Text.Json;
using Artas.Core.Privacy;
using Artas.Core.Security;

namespace Artas.Execution.Tools;

public sealed record MediaChoices(bool Openverse = true, bool Wikimedia = true, bool Pinterest = false, bool Partner = false);

public sealed class PresentationSources
{
    private const string Credential = "artas-pinterest-read";
    private readonly string config;
    private readonly ISecureCredentialStore credentials;
    private static readonly HttpClient Client = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(7), MaxResponseContentBufferSize = 1024 * 1024 };
    public MediaChoices Choices { get; private set; } = new();
    public bool Configured => !string.IsNullOrEmpty(credentials.Read(Credential).Value);

    public PresentationSources(string directory, ISecureCredentialStore store)
    {
        credentials = store;
        config = Path.Combine(directory,"presentation-sources.json");
        try
        {
            if (File.Exists(config))
                Choices = JsonSerializer.Deserialize<MediaChoices>(File.ReadAllText(config)) ?? new(false,false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { Choices = new(false,false); }
    }

    public void Save(MediaChoices next)
    {
        if (next.Pinterest && !Configured) throw new InvalidOperationException("Сначала подключите Pinterest.");
        File.WriteAllText(config+".tmp",JsonSerializer.Serialize(next));
        File.Move(config+".tmp",config,true);
        Choices = next;
    }

    public void SetKey(string value)
    {
        if (value.Length == 0)
        {
            Save(Choices with { Pinterest = false, Partner = false });
            if (Configured && !credentials.TryDelete(Credential,out var error)) throw new InvalidOperationException(error);
            return;
        }
        if (value.Length > 4096 || value.Any(char.IsWhiteSpace) || value.Any(char.IsControl))
            throw new InvalidOperationException("Проверьте токен Pinterest.");
        if (!credentials.TryWrite(Credential,value,out var failure)) throw new InvalidOperationException(failure);
    }

    public async Task<int> TestAsync(PrivacyGateway gateway, bool partner, CancellationToken token) =>
        (await FindPinsAsync("design",partner,gateway,token).ConfigureAwait(false)).Count;

    internal async Task<List<(string ImageUrl,string SourceUrl)>> FindPinsAsync(string query, bool partner,
        PrivacyGateway privacy, CancellationToken token)
    {
        var key = credentials.Read(Credential).Value;
        if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("Токен Pinterest недоступен.");
        var route = partner ? "partner/pins?country_code=US&term=" : "pins?query=";
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri("https://api.pinterest.com/v5/search/"+route+Uri.EscapeDataString(query)));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",key);
        privacy.RecordExternalTransmission(query,"api.pinterest.com","presentation_images","GET Pinterest");
        using var response = await Client.SendAsync(request,token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Pinterest вернул HTTP {(int)response.StatusCode}. Проверьте права приложения.");
        using var data = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        var result = new List<(string,string)>();
        if (data.RootElement.TryGetProperty("items",out var items))
            foreach (var item in items.EnumerateArray().Take(12))
            {
                if (!item.TryGetProperty("media",out var media) || !media.TryGetProperty("images",out var images)
                    || !item.TryGetProperty("id",out var id)) continue;
                var url = images.EnumerateObject().Select(x=>x.Value).Where(x=>x.TryGetProperty("url",out _))
                    .OrderByDescending(x=>x.TryGetProperty("width",out var size) ? size.GetInt32() : 0)
                    .Select(x=>x.GetProperty("url").GetString()).FirstOrDefault();
                if (url is not null && url.StartsWith("https://i.pinimg.com/",StringComparison.OrdinalIgnoreCase))
                    result.Add((url,"https://www.pinterest.com/pin/"+id.GetString()+"/"));
            }
        return result;
    }
}
