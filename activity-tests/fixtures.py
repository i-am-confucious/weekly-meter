from pathlib import Path
import time, sqlite3
home=Path("a b # \u6a21\u578b")
home.mkdir(exist_ok=True)
t=int(time.time())
sources = [
    ('named', 'Desk', 'subagent'),
    ('anonymous', None, 'subagent'),
    ('fallback', 'Helper', None),
    ('blank', '\t \u2003', 'user'),
    ('review', 'Review', 'guardian_review'),
    ('scheduled', 'Daily', 'automation'),
    ('child', 'Task', 'agent_created_thread'),
    ('finished', 'Finished', 'subagent'),
]
with sqlite3.connect(home/'state_5.sqlite') as db:
    db.executescript('''
    PRAGMA journal_mode = WAL;
    drop table if exists threads;
    drop table if exists thread_spawn_edges;
    create table threads(id text primary key, name text, agent_path text, agent_nickname text, thread_source text, model text, archived int, creator_account_id text, updated_at_ms int);
    create table thread_spawn_edges(parent_thread_id text, child_thread_id text);
    insert into thread_spawn_edges values('a','b');
    ''')
    db.executemany("insert into threads values (?, ?, ?, ?, ?, ?, ?, ?, ?)", [
        ('a','My chat',None,None,'user','gpt',0,'A',1000*(t-20)),
        ('b',None,'/root/Read_slowly','Lulu','subagent','gpt',0,'A',1000*(t-2000)),
        ('c',None,'/root','Nora','guardian_review',None,0,None,1000*(t-35)),
        ('d',None,None,None,'user','gpt',0,'B',1000*(t-20)),
        ('e',None,None,None,'subagent','gpt',1,'A',1000*(t-20)),
        ('f',None,None,None,'subagent','gpt',0,'A',1000*(t-20)),
        ('g',None,None,None,'subagent','gpt',0,'A',1000*(t-2000)),
    ])
    db.executemany("insert into threads values (?, null, null, ?, ?, 'gpt', 0, 'C', ?)",
        [(id, nick, source, 1000*(t-(2000 if id=='anonymous' else 20))) for id,nick,source in sources])
    db.execute("alter table threads add column rollout_path text")
    db.execute("update threads set rollout_path='sessions/rollout-b.jsonl' where id='b'")
    db.execute("update threads set rollout_path='sessions/rollout-b.jsonl' where id='d'")
with sqlite3.connect(home/'thread_history_1.sqlite') as db:
    db.executescript('''
    PRAGMA journal_mode = WAL;
    drop table if exists thread_turns;
    drop table if exists thread_items;
    create table thread_turns(thread_id text,turn_id text,started_at int,rollout_ordinal int,status text);
    create table thread_items(thread_id text,turn_id text,item_type text,rollout_ordinal int,completed_at_ms int);
    ''')
    db.executemany('insert into thread_turns values(?,?,?,?,?)',[(x,'T',t-2000,0,'inProgress') for x in 'abcdefg']+[('f','T2',t-22,1,'completed')])
    db.executemany("insert into thread_turns values(?,'T',?,0,?)",
        [(id,t-(5 if id=='anonymous' else 2000),'completed' if id=='finished' else 'inProgress') for id,_,_ in sources])
    db.executemany('insert into thread_items values(?,?,?,?,?)',[('b','T','commandExecution',0,1000*(t-6)),('b','T','reasoning',1,1000*(t-4))])

# The collapsed meter should work even without names, rollout paths, parent
# links, item payloads, or any session files.
minimal=home/'counts-only'
minimal.mkdir(exist_ok=True)
with sqlite3.connect(minimal/'state_5.sqlite') as db:
    db.executescript('''
    drop table if exists threads;
    create table threads(id text primary key, agent_nickname text, thread_source text, archived int, creator_account_id text, updated_at_ms int);
    insert into threads values('agent',null,'subagent',0,'A',0);
    ''')
with sqlite3.connect(minimal/'thread_history_1.sqlite') as db:
    db.executescript('''
    drop table if exists thread_turns;
    drop table if exists thread_items;
    create table thread_turns(thread_id text,turn_id text,started_at int,rollout_ordinal int,status text);
    create table thread_items(thread_id text,turn_id text,rollout_ordinal int,completed_at_ms int);
    ''')
    db.execute("insert into thread_turns values('agent','T',?,0,'inProgress')",(t,))
