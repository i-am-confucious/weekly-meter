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
    create table threads(id text primary key, archived int, creator_account_id text, updated_at_ms int);
    insert into threads values('agent',0,'A',0);
    ''')
with sqlite3.connect(minimal/'thread_history_1.sqlite') as db:
    db.executescript('''
    drop table if exists thread_turns;
    drop table if exists thread_items;
    create table thread_turns(thread_id text,turn_id text,started_at int,rollout_ordinal int,status text);
    create table thread_items(thread_id text,turn_id text,rollout_ordinal int,completed_at_ms int);
    ''')
    db.execute("insert into thread_turns values('agent','T',?,0,'inProgress')",(t,))

# Smart and history queries should work with no titles, agent paths, parent
# links, turn payloads or previously completed session files.
smart=home/'smart'
smart.mkdir(exist_ok=True)
with sqlite3.connect(smart/'state_5.sqlite') as db:
    db.executescript('''
    drop table if exists threads;
    create table threads(id text primary key, thread_source text, agent_nickname text, model text, archived int,
                         creator_account_id text, updated_at_ms int, rollout_path text);
    insert into threads values('live','subagent',null,'gpt',0,'A',0,'sessions/rollout-live.jsonl');
    insert into threads values('chat','user',null,'gpt',0,'A',0,null);
    insert into threads values('agent','subagent',null,'gpt',1,'A',0,null);
    insert into threads values('task','automation','Example','gpt',0,'A',0,null);
    insert into threads values('review','guardian_review','Example',null,0,'A',0,null);
    insert into threads values('other','user',null,'gpt',0,'B',0,null);
    insert into threads values('bulk','user',null,'gpt',0,'D',0,null);
    insert into threads values('legacy',null,'Example','gpt',0,'A',0,null);
    ''')
    db.execute("insert into threads values('space','user',?,'gpt',0,'A',0,null)",('\t\u2003',))
with sqlite3.connect(smart/'thread_history_1.sqlite') as db:
    db.executescript('''
    drop table if exists thread_turns;
    drop table if exists thread_items;
    create table thread_turns(thread_id text,turn_id text,started_at int,completed_at int,duration_ms int,rollout_ordinal int,status text);
    create table thread_items(thread_id text,turn_id text,rollout_ordinal int,completed_at_ms int,item_type text);
    insert into thread_items values('live','T',0,0,'reasoning');
    ''')
    db.execute("insert into thread_turns values('live','T',?,null,null,0,'inProgress')",(t-20,))
    data=[
        ('chat',t-95,t-5,500),     # wall duration wins over recorded milliseconds
        ('agent',t-10,t-10,350),   # subsecond
        ('task',t-26,None,10000),  # derive finish time
        ('review',None,t-20,5000),
        ('space',t-50,t-30,None),
        ('legacy',t-70,t-40,None),
        ('chat',t-80,t-60,None),   # retain multiple completed turns per thread
        ('other',t-20,t-1,10000),
        ('chat',t-10,t+20,1000), ('chat',t+60,None,50),
        ('chat',t-20,t-40,500), ('chat',None,None,500),
        ('chat',t-5,t-5,0), ('chat',t-5,None,-50),
        ('chat',0,t-110,None), ('chat',t-5,None,9223372036854775807),
        ('chat',t-5,'invalid',1000), ('chat',t-5,None,'invalid'),
    ]
    db.executemany("insert into thread_turns values(?,?,?,?,?,?,'completed')",
        ((thread,str(i),start,end,duration,i) for i,(thread,start,end,duration) in enumerate(data)))
    db.executemany("insert into thread_turns values('chat',?,?,?,null,?,?)",
        ((status,t-30,t-4,i,status) for i,status in enumerate(['failed','interrupted','cancelled'],1000)))
    db.executemany("insert into thread_turns values('bulk',?,?,?,null,?,'completed')",
        ((str(i),t-i*2,t-i,i) for i in range(1,3004)))
