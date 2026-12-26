"""Run with OPENBOARD set to a built CLI. All writes use a temporary SQLite file."""

import io
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import importer
import package

PROVIDERS = package.PROVIDERS
NAME = PROVIDERS[0]
if "max" in PROVIDERS:
    import max as max_api
if "notion" in PROVIDERS:
    import notion


class Response(io.BytesIO):
    def __init__(self, content):
        super().__init__(json.dumps(content).encode())
        self.headers = {}


class ImportTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        store = root / "test.sqlite"
        store.touch()
        env = patch.dict(os.environ, OPENBOARD_STORE=str(store), OPENBOARD_ACTOR="test")
        env.start()
        self.addCleanup(env.stop)
        importer.board("project-add", "Example", "--key", "EX")
        self.project = dict(key="EX", settings=dict(source="db", status="Status", due="Due",
                                                   lanes='{"Started":"doing"}'))
        for name in PROVIDERS:
            folder = package.package(root, name)
            importer.board("connector", "add", str(folder), "--yes")

    def check_import(self, name, client):
        with patch.dict(os.environ, OPENBOARD_CONNECTOR=name, OPENBOARD_ACTOR=name):
            for _ in range(2):
                importer.run(name, client, [self.project])
            links = importer.board("connections", "--connector", name)
            self.assertEqual(len(links), 1)
            self.assertEqual(links[0]["outside_id"], "row1")
        tasks = importer.board("tasks", "EX")
        self.assertEqual(len(tasks), 1)
        self.assertEqual(tasks[0]["title"], "Café")
        self.assertEqual(tasks[0]["status"], "doing")
        self.assertEqual(tasks[0]["due"], "2027-01-12")

    @unittest.skipUnless("notion" in PROVIDERS, "Notion connector not present")
    def test_notion(self):
        def post(url, headers, body, method="POST"):
            if method == "GET":
                return Response(dict(properties={"Name": {"type": "title"}, "Status": {"type": "select"}, "Due": {"type": "date"}}))
            self.assertTrue(url.endswith("/data_sources/db/query"))
            if "start_cursor" not in body:
                return Response(dict(results=[], has_more=True, next_cursor="next"))
            props = {"Name": dict(type="title", title=[dict(plain_text="Café")]),
                     "Due": dict(type="date", date=dict(start="2027-01-12T12:00:00Z")),
                     "Status": dict(type="select", select=dict(name="Started"))}
            return Response(dict(results=[dict(id="row1", url="https://example.org/1", properties=props)], has_more=False))

        self.check_import("notion", notion.Client(dict(token="fake"), post))
        self.assertEqual(importer.board("connections")[0]["url"], "https://example.org/1")

    @unittest.skipUnless("max" in PROVIDERS, "Max connector not present")
    def test_max(self):
        def post(url, headers, body):
            if body["method"] == "initialize":
                return Response(dict(id=body["id"], result=dict(protocolVersion="2025-06-18")))
            if "id" not in body:
                return Response({})
            params = body["params"]
            if params["name"] == "databases_get":
                result = dict(properties=[dict(id="title", type="title", name="Name"),
                                          dict(id="a", type="status", name="Status", options=[dict(id="st", name="Started")]),
                                          dict(id="b", type="date", name="Due")])
            elif params["name"] == "databases_list":
                result = dict(databases=[dict(_id="db", properties=[dict(id="a", name="Status"),
                                                                   dict(id="b", name="Due")])])
            else:
                self.assertEqual(params["name"], "databases_query")
                result = dict(records=[dict(_id="row1", title="Café", values=dict(a="st", b="2027-01-12"))])
            return Response(dict(id=body["id"], result=dict(content=[dict(text=json.dumps(result))])))

        self.check_import("max", max_api.Client(dict(endpoint="https://example.org/mcp", token="fake"), post))

    def test_untitled_rows_are_skipped(self):
        class Service:
            schema = {"Status": "select"}

            def __init__(self, *titles):
                self.rows = [dict(id=f"row{i}", title=title, fields={}) for i, title in enumerate(titles)]

            def pages(self, source):
                yield self.rows

        with patch.dict(os.environ, OPENBOARD_CONNECTOR=NAME, OPENBOARD_ACTOR=NAME):
            done = importer.run(NAME, Service("First", "  ", "Third"), [self.project])
            self.assertIn("Imported 2", done["status"])
            self.assertIn("skipped 1 without a title", done["status"])
            # A linked row that lost its title keeps the task, and a filled one comes in.
            done = importer.run(NAME, Service("", "Second", "Third"), [self.project])
            self.assertIn("Imported 1", done["status"])
        self.assertEqual({t["title"] for t in importer.board("tasks", "EX")}, {"First", "Second", "Third"})

    def test_two_way(self):
        class Service:
            schema = {"ID": "text", "Status": "select", "Due": "date", "Notes": "text"}
            rows = []
            trash = False

            def pages(self, source):
                yield [] if self.trash else self.rows

            def create(self, source, title, fields, key):
                self.rows.append(dict(id="record", title=title, fields=fields))
                return "record", "https://example.org/record"

            def update(self, remote, title, fields):
                if title is not None:
                    self.rows[0]["title"] = title
                self.rows[0]["fields"].update(fields)

            def archive(self, remote, archived):
                self.trash = archived

            def archived(self, source, remote):
                return self.trash

        service = Service()
        self.project["settings"].update(identity="ID", archives=True, direction="Two-way", notes="Notes")
        tid = importer.board("add", "EX", "Draft", "--status", "doing", "--notes", "Original")["id"]

        def sync(action=None):
            with patch.dict(os.environ, OPENBOARD_CONNECTOR=NAME, OPENBOARD_ACTOR=NAME):
                return importer.run(NAME, service, [self.project], action)

        sync()
        self.assertEqual(service.rows[0]["fields"]["Notes"], "Original")
        importer.board("edit", tid, "--title", "Local")
        service.rows[0]["fields"]["Due"] = "2027-04-04"
        sync()
        self.assertEqual(service.rows[0]["title"], "Local")
        self.assertEqual(importer.board("show", tid)["due"], "2027-04-04")
        importer.board("edit", tid, "--title", "Local edit")
        service.rows[0]["title"] = "Remote edit"
        self.assertIn("question", sync())
        service.rows[0]["title"] = "Newer remote edit"
        self.assertIn("question", sync("keep-local"))
        sync("keep-remote")
        self.assertEqual(importer.board("show", tid)["title"], "Newer remote edit")
        importer.board("archive", tid)
        sync()
        self.assertTrue(service.trash)
        importer.board("restore", tid)
        sync()
        self.assertFalse(service.trash)
        service.trash = True
        sync()
        self.assertTrue(importer.board("show", tid)["archived"])
        service.trash = False
        sync()
        self.assertFalse(importer.board("show", tid).get("archived"))
        self.assertEqual(len(service.rows), 1)

    @unittest.skipUnless("notion" in PROVIDERS, "Notion connector not present")
    def test_notion_write_contract(self):
        calls = []
        def request(url, headers, body, method="POST"):
            calls.append((method, url, body))
            return Response({"id": "p", "url": "https://example.org/p"})

        client = notion.Client(dict(token="test"), request)
        client.title_key = "Name"
        client.schema = {"Name": "title", "Column": "rich_text", "State": "status",
                         "Tags": "multi_select", "Date": "date"}
        client.create("src", "Task", {"State": "Done", "Column": "marker"}, "marker")
        self.assertEqual(calls[0][2]["parent"]["data_source_id"], "src")
        self.assertEqual(calls[0][2]["properties"]["State"]["status"]["name"], "Done")
        client.update("p", None, {"Date": "", "Tags": [], "Column": "x" * 2300})
        self.assertEqual(calls[-1][0], "PATCH")
        props = calls[-1][2]["properties"]
        self.assertNotIn("Name", props)
        self.assertIsNone(props["Date"]["date"])
        self.assertEqual(len(props["Column"]["rich_text"]), 2)
        client.archive("p", True)
        self.assertEqual(calls[-1][2], {"in_trash": True})
        client.archive("p", False)
        self.assertEqual(calls[-1][2], {"in_trash": False})

    def test_no_credentials(self):
        for name, missing in ((name, "token") for name in PROVIDERS):
            result = importer.board("connector", "run", name, "--check")
            self.assertFalse(result["answer"]["ok"])
            self.assertIn(missing, result["answer"]["message"])

    def test_bad_date_rolls_back_entire_page(self):
        class Broken:
            schema = {"Due": "date"}
            def pages(self, source):
                yield [dict(id="one", title="First", fields={}),
                       dict(id="two", title="Second", fields={"Due": "oops"})]

        with self.assertRaises(ValueError):
            importer.run(NAME, Broken(), [self.project])
        self.assertEqual(importer.board("tasks", "EX"), [])


if __name__ == "__main__":
    unittest.main()
