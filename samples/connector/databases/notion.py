import json
from urllib.parse import quote


def plain(parts):
    return "".join(p.get("plain_text", "") for p in parts)


def property_value(prop):
    kind = prop["type"]
    value = prop.get(kind)
    if not value:
        return None
    if kind in ("title", "rich_text"):
        return plain(value)
    if kind in ("status", "select"):
        return value["name"]
    if kind == "multi_select":
        return [item["name"] for item in value]
    if kind == "date":
        return value["start"]
    if kind == "url":
        return value
    return None


class Client:
    def __init__(self, settings, post):
        self.post = post
        self.headers = {"Authorization": "Bearer " + settings["token"], "Notion-Version": "2025-09-03"}

    def query(self, path, body):
        while True:
            with self.post("https://api.notion.com/v1/" + path, self.headers, body) as response:
                result = json.load(response)
            yield result["results"]
            if not result["has_more"]:
                return
            cursor = result["next_cursor"]
            if not cursor or cursor == body.get("start_cursor"):
                raise ValueError("Notion returned an invalid cursor.")
            body["start_cursor"] = cursor

    def sources(self):
        return [dict(value=s["id"], label=plain(s["title"]) or s["id"])
                for page in self.query("search", {"filter": {"property": "object", "value": "data_source"}})
                for s in page]

    def request(self, method, path, body=None):
        with self.post("https://api.notion.com/v1/" + path, self.headers, body, method=method) as response:
            return json.load(response)

    def pages(self, source):
        props = self.request("GET", "data_sources/" + quote(source, safe=""))["properties"]
        self.schema = {k: v["type"] for k, v in props.items()}
        self.title_key = next(k for k, v in self.schema.items() if v == "title")
        for page in self.query("data_sources/" + quote(source, safe="") + "/query", {"page_size": 100}):
            rows = []
            for record in page:
                if record.get("archived") or record.get("in_trash"):
                    continue
                props = record["properties"]
                title = next(property_value(v) for v in props.values() if v["type"] == "title")
                rows.append(dict(id=record["id"], title=title or "", url=record["url"],
                                 fields={k: property_value(v) for k, v in props.items()}))
            yield rows

    def properties(self, title, fields):
        result = {}
        if title is not None:
            fields = {**fields, self.title_key: title}
        for key, value in fields.items():
            kind = self.schema[key]
            if kind in ("title", "rich_text"):
                parts = [value[i:i+1800] for i in range(0, len(value), 1800)]
                if len(parts) > 100:
                    raise ValueError("Notes exceed the Notion text limit.")
                encoded = [{"type": "text", "text": {"content": part}} for part in parts]
            elif kind == "date":
                encoded = {"start": value} if value else None
            elif kind in ("status", "select"):
                encoded = {"name": value} if value else None
            elif kind == "multi_select":
                encoded = [{"name": name} for name in value]
            else:
                raise ValueError("Choose a writable Notion property for " + key)
            result[key] = {kind: encoded}
        return result

    def create(self, source, title, fields, key):
        page = self.request("POST", "pages", {"parent": {"type": "data_source_id", "data_source_id": source},
                                               "properties": self.properties(title, fields)})
        return page["id"], page["url"]

    def update(self, remote, title, fields):
        self.request("PATCH", "pages/" + quote(remote, safe=""), {"properties": self.properties(title, fields)})

    def archived(self, source, remote):
        page = self.request("GET", "pages/" + quote(remote, safe=""))
        parent = page["parent"].get("data_source_id", "")
        return page.get("in_trash", False) and parent.replace("-", "") == source.replace("-", "")

    def archive(self, remote, archived):
        self.request("PATCH", "pages/" + quote(remote, safe=""), {"in_trash": archived})
