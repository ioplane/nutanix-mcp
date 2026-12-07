<div align="center">

<img src="docs/assets/logo.svg" alt="nutanix-mcp logo" width="160" height="160" />

# nutanix-mcp

**Multi-Protocol Nutanix Documentation & KB RAG Server (.NET 11 · PostgreSQL 18 + pgvector · Shared OpenVINO IR FP16)**

[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![MCP 2.4.1](https://img.shields.io/badge/MCP-2.4.1-0A7E8C)](https://modelcontextprotocol.io/)
[![A2A v1.0](https://img.shields.io/badge/A2A-v1.0-1D4ED8)](https://a2a-protocol.org/)
[![OpenAPI 3.2](https://img.shields.io/badge/OpenAPI-3.2.0-6BA539)](https://spec.openapis.org/oas/latest.html)
[![PostgreSQL 18](https://img.shields.io/badge/PostgreSQL-18.7%20%2B%20pgvector-336791?logo=postgresql&logoColor=white)](https://www.postgresql.org/)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

</div>

---

## Overview

`nutanix-mcp` is a lightweight, zero-model `.NET 11` multi-protocol agent knowledge server over **7,342 Nutanix documents and 247,755 chunks** (AHV, AOS, Prism Central, Flow, NDB, Files, LCM, DR, and KB articles). Embeddings are computed offline on GPU with **`Snowflake/snowflake-arctic-embed-l-v2.0` @ 512d MRL** (`MRR@10 = 0.8947`, `Hit@10 = 92.1%` on Nutanix golden eval) and served on CPU via a single shared **OpenVINO IR FP16** embedder (`http://127.0.0.1:17450`, zero ONNX files at runtime) backed by **PostgreSQL 18.7** (`uuidv7()`, `halfvec(512)` HNSW, bilingual EN+RU FTS GIN, and Row-Level Security).

## Protocols & Surfaces

| Protocol | Endpoint | Capabilities |
|---|---|---|
| **MCP** (Streamable HTTP & `stdio`) | `POST /mcp` | 7 read-only/idempotent tools (`search_docs`, `lookup_section`, `list_documents`, `list_categories`, `get_document`, `get_kb_article`, `get_status`), 5 resource templates (`nutanix://catalog`, `nutanix://categories`, `nutanix://status`, `nutanix://document/{documentId}`, `nutanix://kb/{kbNumber}`), 3 prompts |
| **A2A v1.0** | `GET /.well-known/agent-card.json`, `POST /a2a/v1` | Agent Card discovery + JSON-RPC 2.0 `message/send`, `tasks/get`, `tasks/cancel` |
| **llms.txt** | `GET /llms.txt` | Machine-readable agent manifest & category index |
| **OpenAPI 3.2 + REST** | `GET /openapi/v1.json`, `/api/v1/*` | `/api/v1/search`, `/api/v1/documents`, `/api/v1/categories`, `/api/v1/sections`, `/api/v1/kb/{kbNumber}`, `/api/v1/status` with RFC 9457 `ProblemDetails` |
| **Health & Security** | `GET /healthz`, `GET /readyz` | Live PG18 readiness check, DNS-rebinding `OriginGuard` (CVE-2025-49596), `X-Request-Id`, `nosniff`, `DENY` |

## Quick Start

```bash
dotnet test dotnet/NutanixMcp.slnx -c Release
dotnet run --project dotnet/src/NutanixMcp.Server -- \
  --transport http --bind 127.0.0.1 --port 17456 \
  --embedder-url http://127.0.0.1:17450 \
  --pg-connection "Host=127.0.0.1;Port=5432;Database=nutanix_rag;Username=nutanix_rag_ro;Password=***"
```

## Citation

See [CITATION.cff](CITATION.cff) and companion agent skill [plugin/skills/nutanix-mcp/SKILL.md](plugin/skills/nutanix-mcp/SKILL.md).
