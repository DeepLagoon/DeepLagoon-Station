"""Import verified ahelp decisions from SQLite backups or a metadata-only export.

Default: dry run. Apply only to an offline ahelp database upgraded by Station.
Does not read or export message bodies. Coverage remains explicitly incomplete.
"""
import argparse
import json
import sqlite3
from collections import Counter
from contextlib import closing
from datetime import datetime, timezone, timedelta
from pathlib import Path
from uuid import UUID

START = int(datetime(2026, 12, 1, tzinfo=timezone(timedelta(hours=3))).timestamp())
DECISIONS_SQL = """
    SELECT t.id,t.assignee,t.outcome,MIN(e.created) FROM tickets t JOIN events e ON e.ticket=t.id
    WHERE t.outcome IN (3,4) AND t.assignee IS NOT NULL AND t.assignee<>t.player
        AND t.assignee<>'00000000-0000-0000-0000-000000000000'
        AND e.author=t.assignee AND e.kind IN ('closing','finished')
    GROUP BY t.id HAVING MIN(e.created)>=?
"""


def read_source(path):
    with closing(sqlite3.connect(Path(path).resolve().as_uri() + '?mode=ro', uri=True)) as db:
        db.execute('BEGIN')
        rows = list(db.execute(DECISIONS_SQL, (START,)))
        if db.execute("SELECT 1 FROM sqlite_master WHERE name='ahelp_work' AND type='table'").fetchone():
            rows.extend(db.execute('SELECT ticket,author,outcome,completed FROM ahelp_work'))
        return [dict(zip(('ticket', 'author', 'outcome', 'at'), row)) for row in rows]


def merge_records(records):
    merged = {}
    for row in records:
        ticket, author = str(UUID(row['ticket'])), str(UUID(row['author']))
        if UUID(ticket).int == 0 or UUID(author).int == 0 or type(row['outcome']) is not int or row['outcome'] not in (3, 4) or type(row['at']) is not int or row['at'] < START:
            raise ValueError('Invalid ahelp work metadata')
        item = dict(ticket=ticket, author=author, outcome=row['outcome'], at=row['at'])
        if ticket in merged and merged[ticket] != item:
            raise ValueError('Conflicting decisions for the same ahelp ticket')
        merged[ticket] = item
    return sorted(merged.values(), key=lambda row: (row['at'], row['ticket']))


def apply(target, records):
    # mode=rw prevents accidentally creating a new empty database at a mistyped path.
    with closing(sqlite3.connect(Path(target).resolve().as_uri() + '?mode=rw', uri=True)) as db, db:
        if not db.execute("SELECT 1 FROM sqlite_master WHERE name='ahelp_work' AND type='table'").fetchone():
            raise ValueError('Upgrade Station and stop the server before importing work metadata')
        for item in records:
            old = db.execute('SELECT author,outcome,completed FROM ahelp_work WHERE ticket=?', (item['ticket'],)).fetchone()
            expected = (item['author'], item['outcome'], item['at'])
            if old is not None and old != expected:
                raise ValueError('Conflicting target decision; transaction rolled back')
            db.execute('INSERT OR IGNORE INTO ahelp_work(ticket,author,outcome,completed) VALUES(?,?,?,?)', (item['ticket'], *expected))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', action='append', default=[], help='Verified SQLite backup; repeat for several backups')
    parser.add_argument('--records', action='append', default=[], help='Metadata-only JSON export; repeat if needed')
    parser.add_argument('--export', help='Write deduplicated metadata without messages')
    parser.add_argument('--target', help='Offline upgraded ahelp-tickets.db')
    parser.add_argument('--apply', action='store_true', help='Commit imported metadata; default is dry run')
    args = parser.parse_args()
    if not (args.source or args.records) or args.apply and not args.target:
        parser.error('Supply sources; --apply additionally requires --target')
    rows = [row for path in args.source for row in read_source(path)]
    rows.extend(row for path in args.records for row in json.loads(Path(path).read_text(encoding='utf-8-sig')))
    rows = merge_records(rows)
    if args.export:
        Path(args.export).write_text(json.dumps(rows, indent=2), encoding='utf-8')
    if args.apply:
        apply(args.target, rows)
    print(json.dumps(dict(mode='applied' if args.apply else 'dry-run', decisions=len(rows),
                          outcomes=dict(Counter(row['outcome'] for row in rows)),
                          coverage='Incomplete before tracking was installed; import does not claim full coverage.')))


if __name__ == '__main__':
    main()
