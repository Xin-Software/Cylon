"""Probe the proposed SQLite schema and query model with generated OTLP messages."""

from tempfile import TemporaryDirectory
from pathlib import Path
import sqlite3

from opentelemetry.proto.trace.v1.trace_pb2 import ResourceSpans

def key(n, size):
    return n.to_bytes(size, 'big')

def sample(trace, span, start, parent=0):
    resource = ResourceSpans(schema_url='https://example.org/resource/v1')
    attr = resource.resource.attributes.add(key='resource')
    attr.value.kvlist_value.values.add(key='nested').value.bytes_value = b'\x00\xff'
    resource.resource.dropped_attributes_count = 2
    scope = resource.scope_spans.add(schema_url='https://example.org/scope/v1')
    scope.scope.name = 'source'
    scope.scope.version = '1'
    scope.scope.attributes.add(key='scope').value.array_value.values.add().int_value = 2**63 - 1
    item = scope.spans.add(trace_id=key(trace, 16), span_id=key(span, 8),
                           parent_span_id=key(parent, 8) if parent else b'',
                           start_time_unix_nano=start, end_time_unix_nano=start+1)
    item.attributes.add(key='span').value.bool_value = True
    item.events.add(name='event', time_unix_nano=start).attributes.add(key='event').value.double_value = 1.25
    item.links.add(trace_id=key(5, 16), span_id=key(5, 8))
    item.status.message = 'stored'
    return resource

def save(db, payload, receipt):
    with db:
        for scope in payload.scope_spans:
            for span in scope.spans:
                isolated = ResourceSpans()
                isolated.CopyFrom(payload)
                isolated.ClearField('scope_spans')
                isolated_scope = isolated.scope_spans.add()
                isolated_scope.CopyFrom(scope)
                isolated_scope.ClearField('spans')
                isolated_scope.spans.add().CopyFrom(span)
                db.execute('''
                    INSERT INTO spans VALUES (?, ?, ?, ?, ?)
                    ON CONFLICT(trace_id, span_id) DO UPDATE SET
                        start=excluded.start, raw=excluded.raw
                ''', (span.trace_id, span.span_id, key(span.start_time_unix_nano, 8),
                      receipt, isolated.SerializeToString()))

def list_page(db, start, end, size, after=None, trace=None):
    latest, trace_id = after or (None, None)
    return db.execute('''
        WITH matched AS (
            SELECT trace_id, max(start) AS latest, count(*) AS n
            FROM spans WHERE start >= ? AND start < ? AND (? IS NULL OR trace_id = ?)
            GROUP BY trace_id
        )
        SELECT latest, trace_id, n FROM matched
        WHERE ? IS NULL OR latest < ? OR (latest = ? AND trace_id > ?)
        ORDER BY latest DESC, trace_id ASC LIMIT ?
    ''', (key(start, 8), key(end, 8), trace, trace, latest, latest, latest, trace_id, size + 1)).fetchall()

def detail_page(db, trace, start, end, size, after=None):
    last_start, span_id = after or (None, None)
    return db.execute('''
        SELECT start, span_id, raw FROM spans
        WHERE trace_id=? AND start >= ? AND start < ?
          AND (? IS NULL OR (start, span_id) > (?, ?))
        ORDER BY start, span_id LIMIT ?
    ''', (trace, key(start, 8), key(end, 8), last_start, last_start, span_id, size + 1)).fetchall()

with TemporaryDirectory() as tmp:
    path = Path(tmp) / 'traces.sqlite'
    db = sqlite3.connect(path)
    assert db.execute('PRAGMA journal_mode=WAL').fetchone() == ('wal',)
    db.executescript('''
        CREATE TABLE spans (trace_id BLOB NOT NULL, span_id BLOB NOT NULL, start BLOB NOT NULL,
                            first_receipt INTEGER NOT NULL, raw BLOB NOT NULL,
                            PRIMARY KEY(trace_id,span_id));
        CREATE INDEX spans_time ON spans(start, trace_id, span_id);
        CREATE INDEX spans_receipt ON spans(first_receipt);
    ''')
    t = 2**63 + 4
    original = sample(1, 2, t-1, parent=1)
    save(db, original, 10)
    latest = sample(1, 2, t, parent=1)
    latest.resource.attributes[0].value.string_value = 'replacement'
    latest.scope_spans[0].scope.version = '2'
    save(db, latest, 20)
    assert detail_page(db, key(1, 16), t, t+1, 2)[0][1] == key(2, 8)
    save(db, sample(1, 1, t), 30)
    save(db, sample(2, 1, t), 40)
    save(db, sample(3, 1, t-1), 50)
    db.close()
    db = sqlite3.connect(path)
    assert db.execute('SELECT count(*) FROM spans').fetchone() == (4,)
    raw, receipt = db.execute('SELECT raw, first_receipt FROM spans WHERE trace_id=? AND span_id=?',
                              (key(1, 16), key(2, 8))).fetchone()
    assert ResourceSpans.FromString(raw) == latest and receipt == 10
    nested_raw = detail_page(db, key(2, 16), t, t+1, 1)[0][2]
    assert ResourceSpans.FromString(nested_raw) == sample(2, 1, t)
    detail = detail_page(db, key(1, 16), t, t+1, 1)
    assert [r[1] for r in detail] == [key(1, 8), key(2, 8)]
    assert detail_page(db, key(1, 16), t, t+1, 1, detail[0][:2]) == detail[1:]
    page1 = list_page(db, t-1, t+1, 1)
    page2 = list_page(db, t-1, t+1, 1, page1[0][:2])
    page3 = list_page(db, t-1, t+1, 1, page2[0][:2])
    assert [page[0] for page in (page1, page2, page3)] == [
        (key(t, 8), key(1, 16), 2), (key(t, 8), key(2, 16), 1), (key(t-1, 8), key(3, 16), 1)]
    assert len(page3) == 1
    assert list_page(db, t-1, t, 10) == [(key(t-1, 8), key(3, 16), 1)]
    assert list_page(db, t, t+1, 10, trace=key(2, 16)) == [(key(t, 8), key(2, 16), 1)]
print(f'PASS raw OTLP, restart, upsert, late arrival, time window, trace and span keyset pagination (SQLite {sqlite3.sqlite_version})')
