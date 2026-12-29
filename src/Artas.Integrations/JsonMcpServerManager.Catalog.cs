using System.Text.Json.Nodes;
using Artas.Core.Security;
using Artas.Integrations.Contracts;

namespace Artas.Integrations;

public sealed partial class JsonMcpServerManager
{
    // Called only by explicit desktop actions. Remote data never becomes an instruction.
    public async Task<string> ReadCatalogAsync(string id, string method, string target,
        string arguments, CancellationToken token)
    {
        var server = (await ListAsync(token).ConfigureAwait(false)).SingleOrDefault(x=>x.Id==id && x.Enabled);
        if (server is null || server.TrustLevel == McpTrustLevel.Untrusted)
            throw new InvalidOperationException("Сначала разрешите обращения к серверу.");
        if (target.Length > 1024 || target.Any(char.IsControl) || arguments.Length > 8192
            || SecretTextRedactor.ContainsLikelySecret(arguments+target))
            throw new InvalidOperationException("Проверьте параметры запроса.");
        var payload = new JsonObject();
        switch (method)
        {
            case "resources/read" when Uri.TryCreate(target,UriKind.Absolute,out var uri) && uri.UserInfo.Length == 0:
                payload["uri"] = target;
                break;
            case "prompts/get" when target.Length is > 0 and <= 200:
                var values = JsonNode.Parse(arguments) as JsonObject;
                if (values is null || values.Any(pair => pair.Value is not JsonValue val || !val.TryGetValue<string>(out _)))
                    throw new InvalidOperationException("Укажите строковые значения аргументов.");
                payload["name"] = target;
                payload["arguments"] = values;
                break;
            case "resources/list": case "prompts/list": break;
            default: throw new InvalidOperationException("Недоступная операция MCP.");
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(server.TimeoutSeconds));
        var bearer = server.UseBearerCredential ? ReadCredential(id) : null;
        var output = new List<string>();
        var isList = method.EndsWith("/list",StringComparison.Ordinal);
        for (var page=0; page<5; page++)
        {
            var response = await UseConnectionAsync(server,bearer,(session,ct) =>
                session.ReadCatalogAsync(method,payload.DeepClone().AsObject(),ct),limit.Token).ConfigureAwait(false);
            if (response["result"] is not JsonObject result)
                throw new InvalidOperationException("Сервер отклонил запрос или не поддерживает эту операцию.");
            var field = method switch { "resources/list"=>"resources", "prompts/list"=>"prompts",
                "resources/read"=>"contents", _=>"messages" };
            if (result[field] is not JsonArray entries) throw new InvalidOperationException("Некорректный ответ MCP.");
            foreach (var obj in entries.OfType<JsonObject>().Take(64))
            {
                var line = isList ? (obj["uri"] ?? obj["name"])?.GetValue<string>() + "  " + obj["description"]?.GetValue<string>()
                    : obj["text"]?.GetValue<string>() ?? obj["content"]?["text"]?.GetValue<string>() ?? "[Нет текстового содержимого]";
                output.Add(line[..Math.Min(12000,line.Length)]);
                if (output.Sum(s=>s.Length) >= 24000 || output.Count >= 100) break;
            }
            if (!isList || result["nextCursor"]?.GetValue<string>() is not {Length: >0 and <1024} cursor) break;
            if (page == 4 || output.Count >= 100 || output.Sum(s=>s.Length) >= 24000) { output.Add("[Частичный список]"); break; }
            payload["cursor"] = cursor;
        }
        var text = SecretTextRedactor.Redact(string.Join("\n",output));
        return string.IsNullOrEmpty(bearer) ? text : text.Replace(bearer,"[скрыто]",StringComparison.Ordinal);
    }
}
