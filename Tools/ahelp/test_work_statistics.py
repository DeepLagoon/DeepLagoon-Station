import sqlite3
import tempfile
import unittest
from contextlib import closing
from pathlib import Path
from uuid import uuid4

from work_statistics import START, apply, merge_records, read_source


class ImportTests(unittest.TestCase):
    def test_duplicates_and_conflicts_are_distinguished_and_failed_import_is_atomic(self):
        row = dict(ticket=str(uuid4()), author=str(uuid4()), outcome=3, at=START)
        self.assertEqual(merge_records([row, row]), [row])
        with self.assertRaises(ValueError):
            merge_records([row, row | dict(outcome=4)])
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'ahelp.db'
            with closing(sqlite3.connect(path)) as db, db:
                db.execute('CREATE TABLE ahelp_work(ticket TEXT PRIMARY KEY,author TEXT,outcome INTEGER,completed INTEGER)')
            apply(path, [row]); apply(path, [row])
            with self.assertRaises(ValueError):
                apply(path, [row | dict(ticket=str(uuid4())), row | dict(outcome=4)])
            with closing(sqlite3.connect(path)) as db, db:
                self.assertEqual(db.execute('SELECT COUNT(*) FROM ahelp_work').fetchone()[0], 1)

    def test_backups_export_verdict_time_and_skip_player_or_system_closures(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'legacy.db'
            ticket, author, player = str(uuid4()), str(uuid4()), str(uuid4())
            with closing(sqlite3.connect(path)) as db, db:
                db.execute('CREATE TABLE tickets(id TEXT,assignee TEXT,player TEXT,outcome INTEGER)')
                db.execute('CREATE TABLE events(ticket TEXT,author TEXT,kind TEXT,created INTEGER,text TEXT)')
                db.execute('INSERT INTO tickets VALUES(?,?,?,3)', (ticket, author, player))
                db.executemany('INSERT INTO events VALUES(?,?,?,?,?)', [(ticket, author, 'closing', START, 'PRIVATE'), (ticket, author, 'finished', START + 10, 'PRIVATE')])
                db.execute('INSERT INTO tickets VALUES(?,?,?,5)', (str(uuid4()), author, player))
            self.assertEqual(read_source(path), [dict(ticket=ticket, author=author, outcome=3, at=START)])
            self.assertNotIn('PRIVATE', str(read_source(path)))


if __name__ == '__main__':
    unittest.main()
