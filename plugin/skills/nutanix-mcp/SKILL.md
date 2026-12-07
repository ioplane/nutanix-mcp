---
name: nutanix-mcp
description: Grounded Nutanix documentation and KB retrieval (AHV, AOS, Prism Central, Flow, NDB, Files, LCM, DR) via nutanix-mcp Streamable HTTP MCP, A2A v1.0, and REST API.
---

# nutanix-mcp

Use `nutanix-mcp` whenever answering Nutanix architecture, configuration, CLI (`acli`, `ncli`, `ncc`), LCM upgrade, or KB troubleshooting questions.

## Protocol Workflow

1. **Discover categories** when unsure of scope: call `list_categories` or read `nutanix://categories`.
2. **Search hybrid index**: call `search_docs(query, topK=8, dedupPerSection=true)` (supports EN & RU queries and expands AHV/AOS/PC/PE/CVM/NDB/LCM/DSF acronyms automatically).
3. **Direct KB lookup**: whenever a `KB-NNNNN` number is mentioned or returned, call `get_kb_article(kbNumber)` (or read `nutanix://kb/{kbNumber}`) to verify full resolution steps.
4. **Hydrate full sections**: call `lookup_section(documentId, sectionTitle)` before quoting CLI flags or limits.
5. **Cite every claim**: include `[Document Title / KB-NNNNN, section, chunk_id]`. Never invent Nutanix limits, commands, or KB resolutions outside retrieved passages.
