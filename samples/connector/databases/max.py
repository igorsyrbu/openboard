"""Max databases through a Streamable HTTP MCP server."""

import json
from urllib.parse import quote, urlsplit


class Client:
    def __init__(self, settings, post):
        self.url = settings["endpoint"]
        target = urlsplit(self.url)
        if target.scheme != "https" or not target.hostname or target.username or target.fragment:
            raise ValueError("Use the HTTPS URL of your trusted Max MCP server.")
        self.post = post
        self.workspace = settings.get("workspace")
        self.headers = {"Authorization": "Bearer " + settings["token"],
                        "Accept": "application/json, text/event-stream"}
        self.sequence = 0
        hello = self.rpc("initialize", dict(protocolVersion="2025-06-18", capabilities={},
                                            clientInfo=dict(name="openboard", version="0.1.0")))
        self.headers["MCP-Protocol-Version"] = hello["protocolVersion"]
        self.rpc("notifications/initialized", {}, notify=True)

    def rpc(self, method, params, notify=False):
        self.sequence += 1
        request = dict(jsonrpc="2.0", method=method, params=params)
        if not notify:
            request["id"] = self.sequence
        with self.post(self.url, self.headers, request) as response:
            session = response.headers.get("Mcp-Session-Id")
            if session:
                self.headers["Mcp-Session-Id"] = session
            if notify:
                return
            if "text/event-stream" in response.headers.get("Content-Type", ""):
                data = []
                for line in response:
                    if line.startswith(b"data:"):
                        data.append(line[5:].strip())
                    elif not line.strip() and data:
                        reply = json.loads(b"\n".join(data))
                        if reply.get("id") == self.sequence:
                            break
                        data.clear()
                else:
                    raise ValueError("Max closed the stream before responding.")
            else:
                reply = json.load(response)
        if reply.get("id") != self.sequence or "error" in reply:
            raise ValueError("Max rejected the MCP request. Check server and database access.")
        return reply["result"]

    def tool(self, name, /, **arguments):
        if self.workspace:
            arguments["workspace"] = self.workspace
        result = self.rpc("tools/call", dict(name=name, arguments=arguments))
        if result.get("isError"):
            raise ValueError("Max rejected the operation. Check the workspace and access.")
        return result.get("structuredContent") or json.loads(result["content"][0]["text"])

    def databases(self):
        return self.tool("databases_list")["databases"]

    def sources(self):
        return [dict(value=db["_id"], label=db.get("title") or db["_id"]) for db in self.databases()]

    def record_url(self, record):
        return "https://" + urlsplit(self.url).netloc + "/p/" + quote(record, safe="")

    def pages(self, source):
        props = self.tool("databases_get", databaseId=source)["properties"]
        self.schema = {p["name"]: p["type"] for p in props}
        self.title_key = next(p["id"] for p in props if p["type"] == "title")

        def read(record, prop):
            value = record["values"].get(prop["id"])
            options = {o["id"]: o["name"] for o in prop.get("options", [])}
            if isinstance(value, list):
                return [options.get(v, v) for v in value]
            return options.get(value, value) if isinstance(value, str) else value

        cursor = 0
        while True:
            result = self.tool("databases_query", databaseId=source, limit=100, cursor=cursor)
            yield [dict(id=r["_id"], title=r["title"], url=self.record_url(r["_id"]),
                        fields={p["name"]: read(r, p) for p in props if p["type"] != "title"})
                   for r in result["records"]]
            following = result.get("nextCursor")
            if following is None:
                return
            if following <= cursor:
                raise ValueError("Max returned an invalid cursor.")
            cursor = following

    def create(self, source, title, fields, key):
        item = self.tool("records_create", databaseId=source, title=title, values=fields,
                         idempotencyKey=key)["record"]
        return item["_id"], self.record_url(item["_id"])

    def update(self, remote, title, fields):
        values = {k: (v if v != "" else None) for k, v in fields.items()}
        if title is not None:
            values[self.title_key] = title
        self.tool("records_update", id=remote, values=values)

    def archived(self, source, remote):
        result = self.tool("pages_get", id=remote)
        return result["inTrash"] and result["page"].get("databaseId") == source and not result.get("trashedWith")

    def archive(self, remote, archived):
        self.tool("pages_archive" if archived else "pages_restore", id=remote)
