"""Run with python3 -B -m unittest discover -s samples/connector/github-merges."""
import io
import json
import unittest
from unittest.mock import patch
from urllib.error import HTTPError

import merges

REPO = "example/app"
BASE = f"https://github.com/{REPO}/pull/"
PROJECTS = [{"key": "WEB", "settings": {"repository": "Example/App"}}]
WHEN = "2026-01-01T12:00:00Z"


def task(*urls, **fields):
    return dict(id="WEB-1", status="doing",
                links=[{"kind": "evidence", "target": url} for url in urls], **fields)


def pull(number, merged_at):
    return dict(number=number, merged_at=merged_at, html_url=BASE + str(number))


def answer(content):
    return io.BytesIO(json.dumps(content).encode())


class MergeTests(unittest.TestCase):
    def test_evidence(self):
        self.assertEqual(merges.linked(task(BASE + "5#discussion", BASE + "5/"), REPO), {5})
        for other in ["https://github.com/other/app/pull/1", BASE + "2/files"]:
            self.assertFalse(merges.linked(task(BASE + "5", other), REPO))
        self.assertFalse(merges.linked(task("https://github.com/example/app/issues/1"), REPO))

    @patch("merges.urlopen")
    def test_newest_page_then_older_pulls_by_number(self, fetch):
        fetch.side_effect = [answer([pull(300, WHEN), pull(299, None)]), answer(pull(2, WHEN)),
                             HTTPError("", 404, "Not Found", {}, None)]
        self.assertEqual(merges.merged_pulls(REPO, {2, 7, 299, 300}), {2: WHEN, 300: WHEN})
        urls = [call.args[0].full_url for call in fetch.call_args_list]
        self.assertIn("per_page=100", urls[0])
        self.assertEqual([url.rsplit("/", 1)[1] for url in urls[1:]], ["2", "7"])

    @patch("merges.urlopen")
    def test_rate_limit_stops_the_run(self, fetch):
        fetch.side_effect = [answer([]), HTTPError("", 403, "rate limit exceeded", {}, None)]
        with self.assertRaises(HTTPError):
            merges.merged_pulls(REPO, {2})

    @patch("merges.urlopen")
    def test_no_links_means_no_request(self, fetch):
        self.assertEqual(merges.merged_pulls(REPO, set()), {})
        fetch.assert_not_called()

    @patch("merges.board")
    @patch("merges.open_tasks")
    @patch("merges.merged_pulls")
    def test_all_required_and_preview(self, pulls, read, board):
        item = task(BASE + "1", BASE + "2")
        read.return_value = [item]
        pulls.return_value = {1: WHEN}
        merges.sync(PROJECTS, False)
        pulls.return_value[2] = WHEN
        self.assertTrue(merges.sync(PROJECTS, True)["ok"])
        board.assert_not_called()
        board.return_value = item
        merges.sync(PROJECTS, False)
        edit = board.call_args.args
        self.assertEqual(edit[:-1], ("edit", "WEB-1", "--status", "done", "--append-notes"))
        self.assertIn(BASE + "1", edit[-1])
        self.assertIn(BASE + "2", edit[-1])
        self.assertIn(WHEN, edit[-1])

    @patch("merges.board")
    @patch("merges.open_tasks", return_value=[task(BASE + "1")])
    @patch("merges.merged_pulls", return_value={1: WHEN})
    def test_recheck_before_edit(self, pulls, read, board):
        for change in [dict(archived=True), dict(status="done"), dict(agent_session="working"),
                       dict(agent_session="blocked"), dict(links=[]), task(BASE + "2")]:
            board.return_value = {**task(BASE + "1"), **change}
            merges.sync(PROJECTS, False)
            board.assert_called_once_with("show", "WEB-1")
            board.reset_mock()

    @patch("merges.board")
    @patch("merges.open_tasks", return_value=[task(BASE + "1")])
    @patch("merges.urlopen", side_effect=TimeoutError)
    def test_failed_request_never_finishes_tasks(self, fetch, read, board):
        with self.assertRaises(TimeoutError):
            merges.sync(PROJECTS, False)
        board.assert_not_called()
