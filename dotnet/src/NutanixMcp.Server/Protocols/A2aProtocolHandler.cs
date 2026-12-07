using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NutanixMcp.Core.Models;
using NutanixMcp.Server.Mcp;
using NutanixMcp.Server.Services;

namespace NutanixMcp.Server.Protocols;

public sealed record A2aAgentCard
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Version { get; init; }
    public required string ProtocolVersion { get; init; }
    public required Uri Url { get; init; }
    public required IReadOnlyList<A2aInterfaceDescriptor> SupportedInterfaces { get; init; }
    public required IReadOnlyList<string> DefaultInputModes { get; init; }
    public required IReadOnlyList<string> DefaultOutputModes { get; init; }
    public required A2aCapabilities Capabilities { get; init; }
    public required IReadOnlyList<A2aSkillDescriptor> Skills { get; init; }
}

public sealed record A2aInterfaceDescriptor
{
    public required Uri Url { get; init; }
    public required string ProtocolBinding { get; init; }
    public required string ProtocolVersion { get; init; }
}

public sealed record A2aCapabilities
{
    public bool Streaming { get; init; }
    public bool PushNotifications { get; init; }
    public bool StateTransitionHistory { get; init; }
}

public sealed record A2aSkillDescriptor
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required IReadOnlyList<string> Tags { get; init; }
    public required IReadOnlyList<string> Examples { get; init; }
}

public sealed record A2aTaskRecord
{
    public required string TaskId { get; init; }
    public required string ContextId { get; init; }
    public required string State { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset UpdatedAtUtc { get; init; }
    public required string Query { get; init; }
    public required string StatusMessage { get; init; }
    public SearchResponse? SearchResponse { get; init; }
}

public sealed class A2aProtocolHandler
{
    public const string StateCompleted = "TASK_STATE_COMPLETED";
    public const string StateCanceled = "TASK_STATE_CANCELED";

    private const int MaxStoredTasks = 512;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private readonly IRagKnowledgeService _service;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, A2aTaskRecord> _tasks = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _taskOrder = new();

    public A2aProtocolHandler(IRagKnowledgeService service, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<A2aAgentCard> BuildAgentCardAsync(Uri baseUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        string cleanBase = baseUri.AbsoluteUri.TrimEnd('/');
        Uri rpcUri = new($"{cleanBase}/a2a/v1");
        CorpusStatusSnapshot status = await _service.GetStatusAsync(cancellationToken);

        return new A2aAgentCard
        {
            Name = ServerIdentity.Name,
            Description = string.Create(
                CultureInfo.InvariantCulture,
                $"Grounded Nutanix documentation and KB RAG specialist over {status.DocumentCount} documents ({status.ChunkCount} chunks) powered by {status.ModelId} ({status.Dimension}d MRL) and {status.ActiveSearchBackend}."),
            Version = ServerIdentity.Version,
            ProtocolVersion = "1.0",
            Url = rpcUri,
            SupportedInterfaces =
            [
                new A2aInterfaceDescriptor
                {
                    Url = rpcUri,
                    ProtocolBinding = "JSONRPC",
                    ProtocolVersion = "1.0",
                },
            ],
            DefaultInputModes = ["text/plain", "application/json"],
            DefaultOutputModes = ["text/markdown", "application/json"],
            Capabilities = new A2aCapabilities
            {
                Streaming = false,
                PushNotifications = false,
                StateTransitionHistory = true,
            },
            Skills =
            [
                new A2aSkillDescriptor
                {
                    Id = "search_nutanix_docs",
                    Name = "Hybrid Nutanix Documentation & KB Search",
                    Description = "Semantic + bilingual FTS RRF search across AHV, AOS, Prism Central, Flow, NDB, Files, LCM, and KB articles.",
                    Tags = ["nutanix", "ahv", "aos", "prism", "flow", "ndb", "kb", "rag"],
                    Examples =
                    [
                        "How does AHV virtual switch VLAN configuration work?",
                        "Nutanix Prism Central Flow microsegmentation policy limits",
                        "Как выполнить обновление кластера через Nutanix LCM?",
                    ],
                },
                new A2aSkillDescriptor
                {
                    Id = "lookup_nutanix_kb",
                    Name = "Direct KB Article Lookup",
                    Description = "Retrieve complete Nutanix KB articles by KB-NNNNN identifier.",
                    Tags = ["nutanix", "kb", "troubleshooting"],
                    Examples = ["Retrieve full remediation steps for a Nutanix KB article."],
                },
            ],
        };
    }

    public async Task<string> HandleJsonRpcAsync(string requestBody, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(requestBody))
        {
            return BuildErrorResponse(null, -32700, "Parse error: empty JSON-RPC payload.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(requestBody);
        }
        catch (JsonException ex)
        {
            return BuildErrorResponse(null, -32700, $"Parse error: {ex.Message}");
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return BuildErrorResponse(null, -32600, "Invalid Request: root must be a JSON object.");
            }

            JsonNode? idNode = root.TryGetProperty("id", out JsonElement idElem)
                ? JsonNode.Parse(idElem.GetRawText())
                : null;

            if (!root.TryGetProperty("jsonrpc", out JsonElement verElem)
                || !string.Equals(verElem.GetString(), "2.0", StringComparison.Ordinal))
            {
                return BuildErrorResponse(idNode, -32600, "Invalid Request: 'jsonrpc' must be '2.0'.");
            }

            if (!root.TryGetProperty("method", out JsonElement methodElem)
                || methodElem.ValueKind != JsonValueKind.String)
            {
                return BuildErrorResponse(idNode, -32600, "Invalid Request: 'method' string is required.");
            }

            string method = methodElem.GetString() ?? string.Empty;
            JsonElement? paramsElem = root.TryGetProperty("params", out JsonElement p) ? p : null;

            return method switch
            {
                "message/send" or "SendMessage" => await HandleMessageSendAsync(idNode, paramsElem, cancellationToken),
                "tasks/get" or "GetTask" => HandleTasksGet(idNode, paramsElem),
                "tasks/cancel" or "CancelTask" => HandleTasksCancel(idNode, paramsElem),
                _ => BuildErrorResponse(idNode, -32601, $"Method not found: '{method}'."),
            };
        }
    }

    private async Task<string> HandleMessageSendAsync(JsonNode? idNode, JsonElement? paramsElem, CancellationToken ct)
    {
        if (paramsElem is null || paramsElem.Value.ValueKind != JsonValueKind.Object)
        {
            return BuildErrorResponse(idNode, -32602, "Invalid params: expected JSON object containing 'message'.");
        }

        JsonElement p = paramsElem.Value;
        if (!p.TryGetProperty("message", out JsonElement msgElem) || msgElem.ValueKind != JsonValueKind.Object)
        {
            return BuildErrorResponse(idNode, -32602, "Invalid params: 'message' object is required.");
        }

        string queryText = ExtractTextFromMessage(msgElem);
        if (string.IsNullOrWhiteSpace(queryText) || queryText.Length > RagKnowledgeService.MaxQueryLength)
        {
            return BuildErrorResponse(idNode, -32602, "Invalid params: query must be non-empty and within length limits.");
        }

        int topK = TryGetInt(p, "topK", 5);
        string? category = TryGetString(p, "category");
        string? product = TryGetString(p, "product");
        string? version = TryGetString(p, "version");
        bool dedup = TryGetBool(p, "dedupPerSection");

        string contextId = TryGetString(msgElem, "contextId") ?? TryGetString(p, "contextId") ?? Guid.NewGuid().ToString("N");
        string taskId = Guid.NewGuid().ToString("N");
        DateTimeOffset now = _timeProvider.GetUtcNow();

        SearchResponse searchResponse = await _service.SearchAsync(
            new SearchRequest(queryText, topK, category, product, version, dedup, WithDiagnostics: true),
            ct);

        A2aTaskRecord record = new()
        {
            TaskId = taskId,
            ContextId = contextId,
            State = StateCompleted,
            CreatedAtUtc = now,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
            Query = queryText,
            StatusMessage = string.Create(CultureInfo.InvariantCulture, $"Retrieved {searchResponse.TotalMatches} grounded passages via {searchResponse.Backend}."),
            SearchResponse = searchResponse,
        };

        StoreTask(record);
        return BuildTaskSuccessResponse(idNode, record);
    }

    private string HandleTasksGet(JsonNode? idNode, JsonElement? paramsElem)
    {
        string? taskId = ExtractTaskId(paramsElem);
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return BuildErrorResponse(idNode, -32602, "Invalid params: 'taskId' is required.");
        }

        return _tasks.TryGetValue(taskId, out A2aTaskRecord? record)
            ? BuildTaskSuccessResponse(idNode, record)
            : BuildErrorResponse(idNode, -32004, $"Task not found: '{taskId}'.");
    }

    private string HandleTasksCancel(JsonNode? idNode, JsonElement? paramsElem)
    {
        string? taskId = ExtractTaskId(paramsElem);
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return BuildErrorResponse(idNode, -32602, "Invalid params: 'taskId' is required.");
        }

        if (!_tasks.TryGetValue(taskId, out A2aTaskRecord? existing))
        {
            return BuildErrorResponse(idNode, -32004, $"Task not found: '{taskId}'.");
        }

        A2aTaskRecord updated = existing with
        {
            State = StateCanceled,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
            StatusMessage = "Task canceled by caller.",
        };
        _tasks[taskId] = updated;
        return BuildTaskSuccessResponse(idNode, updated);
    }

    private void StoreTask(A2aTaskRecord record)
    {
        if (_tasks.TryAdd(record.TaskId, record))
        {
            _taskOrder.Enqueue(record.TaskId);
            while (_tasks.Count > MaxStoredTasks && _taskOrder.TryDequeue(out string? oldest))
            {
                _tasks.TryRemove(oldest, out _);
            }
        }
    }

    private static string ExtractTextFromMessage(JsonElement msgElem)
    {
        if (!msgElem.TryGetProperty("parts", out JsonElement partsElem) || partsElem.ValueKind != JsonValueKind.Array)
        {
            return TryGetString(msgElem, "text") ?? string.Empty;
        }

        List<string> pieces = [];
        int count = partsElem.GetArrayLength();
        for (int i = 0; i < count; i++)
        {
            JsonElement part = partsElem[i];
            if (part.ValueKind == JsonValueKind.Object)
            {
                string? text = TryGetString(part, "text");
                if (!string.IsNullOrWhiteSpace(text))
                {
                    pieces.Add(text.Trim());
                }
            }
        }

        return string.Join("\n", pieces);
    }

    private static string? ExtractTaskId(JsonElement? paramsElem)
    {
        if (paramsElem is null || paramsElem.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return TryGetString(paramsElem.Value, "taskId") ?? TryGetString(paramsElem.Value, "id");
    }

    private static string? TryGetString(JsonElement obj, string propName)
    {
        return obj.TryGetProperty(propName, out JsonElement val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;
    }

    private static int TryGetInt(JsonElement obj, string propName, int fallback)
    {
        return obj.TryGetProperty(propName, out JsonElement val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int parsed)
            ? parsed
            : fallback;
    }

    private static bool TryGetBool(JsonElement obj, string propName)
    {
        return obj.TryGetProperty(propName, out JsonElement val)
            && (val.ValueKind == JsonValueKind.True || val.ValueKind == JsonValueKind.False)
            && val.GetBoolean();
    }

    private static string BuildTaskSuccessResponse(JsonNode? idNode, A2aTaskRecord record)
    {
        JsonArray artifacts = [];
        if (record.SearchResponse is not null)
        {
            JsonNode? dataNode = JsonSerializer.SerializeToNode(record.SearchResponse, JsonOptions);
            artifacts.Add(new JsonObject
            {
                ["artifactId"] = $"{record.TaskId}-grounded-evidence",
                ["name"] = "grounded_nutanix_evidence",
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["kind"] = "text", ["text"] = record.SearchResponse.GroundedSummary },
                    new JsonObject { ["kind"] = "data", ["data"] = dataNode },
                },
            });
        }

        JsonObject envelope = new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode?.DeepClone(),
            ["result"] = new JsonObject
            {
                ["task"] = new JsonObject
                {
                    ["id"] = record.TaskId,
                    ["taskId"] = record.TaskId,
                    ["contextId"] = record.ContextId,
                    ["state"] = record.State,
                    ["status"] = new JsonObject
                    {
                        ["state"] = record.State,
                        ["timestamp"] = record.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                        ["message"] = new JsonObject
                        {
                            ["role"] = "agent",
                            ["parts"] = new JsonArray
                            {
                                new JsonObject { ["kind"] = "text", ["text"] = record.StatusMessage },
                            },
                        },
                    },
                    ["artifacts"] = artifacts,
                },
            },
        };

        return envelope.ToJsonString(JsonOptions);
    }

    private static string BuildErrorResponse(JsonNode? idNode, int code, string message)
    {
        JsonObject envelope = new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode?.DeepClone(),
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
            },
        };
        return envelope.ToJsonString(JsonOptions);
    }
}
