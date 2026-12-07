// Local test server only; never an app entrypoint or production fallback. Serves

// the real built companion, with a synthetic facade and no outbound requests.

// Generate the short-lived test certificate as documented in README first.

import { createServer } from 'node:https';

import { readFileSync, realpathSync, statSync } from 'node:fs';

import { resolve, extname, sep } from 'node:path';

import { fileURLToPath } from 'node:url';

import { unavailableHealth } from '../../../app/build/server/healthState.js';
import { chosenEncoding, serveStatic } from '../../../app/build/server/node.js';
import { brotliCompressSync, gzipSync } from 'node:zlib';
import { applyFeedback, feedbackInput } from '../../../app/build/src/insights.js';

import { assertGraphPage } from '../../../app/build/src/validation.js';

import { cleanDashboard } from '../../../app/build/src/dashboards.js';

import { cleanOverview } from '../../../app/build/src/connections.js';

import { vaultFixture } from './fixture-vault.mjs';

const root = fileURLToPath(new URL('../../../app/dist/', import.meta.url));
const realRoot = realpathSync(root);

const certificate = fileURLToPath(new URL('../build/fixture/server.p12', import.meta.url));

const now = new Date().toISOString();

const titles = ['Garden plan', 'Reading list', 'Weekend walk', 'Kitchen notes', 'Library project', 'Seed calendar', 'Trail map', 'Workshop', 'Sketchbook', 'Spring ideas'];

const nodes = titles.map((title, i) => {

  const identity = { provider: 'second-brain', account: 'fixture', externalId: `note-${i}` };

  return { id: `second-brain:fixture:note-${i}`, title, type: 'memory', overview: 'Synthetic emulator record',

    groups: [{id:'fixture',label:'Emulator fixtures'}], provenance: {sourceId:'second-brain',recordId:`note-${i}`,observedAt:now,demo:false},

    resource: {identity,canonicalUrl:null,sourceUrl:null,sourceModifiedAt:now,retrievedAt:now,revision:'1',owner:'Fixture',

      access:{scope:'household',canRead:true,canOpen:false}, availability:'available',representation:'original',

      content:`# ${title}\n\nFixture source opened successfully.\n\nThis non-sensitive record exists only on the disposable local test server.`} };

});

const edges = nodes.slice(1).map((n,i)=>({id:`edge-${i}`,source:nodes[i].id,target:n.id,type:'part_of_project',directed:true,

  verification:'verified',strength:.6,origin:{...n.resource.identity,externalId:`edge-${i}`},relationship:'Synthetic project connection',

  evidence:[{resourceId:n.id,excerpt:'Fixture citation',locator:'test',retrievedAt:now}],sourceModifiedAt:now,retrievedAt:now}));

const graph = {nodes,edges,nextCursor:null,cursors:{},completeness:'complete',issues:[]};

assertGraphPage(graph);

const extendedNodes=Array.from({length:360},(_,i)=> {

  const source=nodes[i%nodes.length];const id=`second-brain:fixture:large-${i}`;

  return {...source,id,title:`${['Garden','Library','Workshop','Walking','Cooking','Reading'][Math.floor(i/50)%6]} ${i+1}`,

    resource:{...source.resource,identity:{...source.resource.identity,externalId:`large-${i}`}}};

});

const extendedEdges=extendedNodes.slice(1,300).filter((_,i)=>(i+1)%50!==0).map(n=> {

 const i=extendedNodes.indexOf(n);const hub=Math.floor(i/50)*50;

 return {...edges[0],id:`large-edge-${i}`,source:extendedNodes[i%4===0?hub:i-1].id,target:n.id};

});

const largeGraph={...graph,nodes:extendedNodes,edges:extendedEdges,completeness:'partial',nextCursor:'fixture-next'};

const disconnectedGraph={...graph,nodes:extendedNodes.slice(0,64),edges:[]};

// Geometry regressions: every record is synthetic. The dense case is one
// connected component with three strongly linked neighborhoods and cross-links.
const geometryNodes=extendedNodes.slice(0,84);
const geometryEdges=[];
const addGeometryEdge=(a,b)=>geometryEdges.push({...edges[0],id:`geometry-${a}-${b}`,source:geometryNodes[a].id,target:geometryNodes[b].id});
for(let a=0;a<84;a++) for(let step=1;step<=5;step++) {
  const base=Math.floor(a/28)*28;const b=base+(a-base+step)%28;
  if(a<b)addGeometryEdge(a,b);
}
for(let a=0;a<56;a+=7)addGeometryEdge(a,a+28);
const denseGraph={...graph,nodes:geometryNodes,edges:geometryEdges};
const hubGraph={...graph,nodes:geometryNodes,edges:geometryNodes.slice(1).map((n,i)=>({...edges[0],id:`hub-${i}`,source:geometryNodes[0].id,target:n.id}))};
assertGraphPage(denseGraph);assertGraphPage(hubGraph);

assertGraphPage(largeGraph);assertGraphPage(disconnectedGraph);



const boards = ['Garden overview','Reading overview'].map((title,i)=>({id:`00000000-0000-4000-8000-00000000000${i+1}`,version:1,latest:1,title,

  description:'Synthetic emulator dashboard',stars:[{graphId:nodes[i].id,title:nodes[i].title}],note:'Fixture version',restoredFrom:null,

  savedAt:now,createdAt:now,updatedAt:now,versions:[{version:1,note:'Fixture version',restoredFrom:null,savedAt:now}],writes:[],editsAllowed:false,corners:[],

  layout:null,layoutWhole:true,layoutRevision:0,layoutNote:null,layoutSavedAt:null,

  feeds:[{name:'progress',kind:'log',log:'fixture',subject:'household'}],

  html:`<style>body{font-family:system-ui;color:#d1e9e2;background:#14252b;margin:0;padding:18px}small{color:#8db8ab}h1{font-size:17px}strong{font-size:36px;color:#8dd7c0}p{line-height:1.5}html[data-mode=card] body{padding:12px}html[data-mode=card] small{font-size:8px}html[data-mode=card] h1{font-size:13px;margin:6px 0}html[data-mode=card] strong{font-size:32px}html[data-mode=card] p{font-size:11px;margin:6px 0}</style><small>EMULATOR FIXTURE</small><h1>${title}</h1><strong id="count">Loading</strong><p>tasks ready for the weekend</p><script>rhythm.onData(d=>{document.getElementById('count').textContent=d.feeds.progress.ready})</script>`}));

// Realistic authored and generated paths using only synthetic, declared feeds.

boards[0].html = `<meta name="rhythm-launcher-preview" content="1"><style>body{padding:13px;color:#d8eee5}header{font-size:11px;color:#bad8cb;margin:0 0 10px}strong{display:block;font:500 23px/1.2 var(--rhythm-display);letter-spacing:-.5px}p{font-size:11px;line-height:1.4;margin:8px 0}small{font-size:8px;color:#91b6a5}</style><header>Garden overview</header><strong id="count"></strong><p id="note"></p><small>Authored preview · synthetic</small><script>rhythm.onData(d=>{const f=d.feeds.progress;if(f.status!=='ok')throw Error('unavailable');document.getElementById('count').textContent=f.entries.length+' entries';document.getElementById('note').textContent=f.entries.at(-1).note})</script>`;

boards[1].feeds=[{name:'progress',kind:'data',star:nodes[1].id,by:'reading',days:14}];

const extraId='00000000-0000-4000-8000-000000000003';
const olderBoard = {
  ...boards[1], id: '00000000-0000-4000-8000-000000000004', title: 'Saffron dashboard',
  html: '<h1>Saffron dashboard</h1><p id="reading"></p><script>rhythm.onData(({feeds})=>{const row=feeds.progress.rows.at(-1);document.querySelector("#reading").textContent=row.value+" "+row.unit+" of reading";})</script>',
};

let created=null;

// Open in T3 (mode t3-links): the household's Connections list as the app answers it (cleanOverview), with one synthetic
// T3 environment whose session links start at t3Prefix, and a created dashboard's sessions feed with three links: one
// under it, one shaped like it elsewhere, and one plain page elsewhere. Every address is .invalid: nothing is reached.
const t3Prefix='https://t3.example.invalid/threads/env-fixture/';
const t3Links={t3:t3Prefix+'thread-1',shaped:'https://elsewhere.example.invalid/threads/env-fixture/thread-2',plain:'https://elsewhere.example.invalid/page'};
const runtimeExample=JSON.parse(readFileSync(new URL('../../../contracts/fixtures/app_connectors.runtime.example.json',import.meta.url))).connection;
const t3Connections={available:true,...cleanOverview({engine:{version:'0.1.0',build:'000000000000'},protocols:[1],connectors:[],
  connections:[{...runtimeExample,account:'env-fixture',runtime:{...runtimeExample.runtime,linkPrefix:t3Prefix}}]})};
if(t3Connections.connections?.[0]?.runtime?.linkPrefix!==t3Prefix) throw new Error('Invalid fixture connections');
const t3Sessions={kind:'sessions',status:'ok',asOf:now,sessions:Object.entries(t3Links).map(([thread,link])=>({thread,title:'Synthetic '+thread,link}))};

const feedFor=(board)=>board.id===boards[0].id ? {kind:'log',log:'fixture',status:'ok',asOf:now,ready:7,entries:Array.from({length:7},(_,i)=>({date:'2026-11-'+String(i+6).padStart(2,'0'),type:'note',note:i===6?'Sow basil beside the sunny window.':'Water the seedlings.'}))} : board.id===extraId ? {kind:'contents',status:'ok',asOf:now,star:{graphId:nodes[2].id,title:'Weekend trail'},title:'Weekend trail',text:'Meet at the lake entrance. Bring water and a light jacket.'} : {kind:'data',status:'ok',asOf:now,star:{graphId:nodes[1].id,title:'Reading'},by:'reading',metrics:[{metric:'reading',label:'Reading time',unit:'min'}],rows:[12,18,15,24,21,30,28].map((value,i)=>({metric:'reading',unit:'min',date:'2026-11-'+String(i+6).padStart(2,'0'),value}))};

// Signed in as a person (modes signed-in, signed-in-old for an app from before the launcher could open its places, and
// signed-in-other for someone else on the same phone): every answer carries that person's read scope, as an install with
// family sign-in sends it, and the list holds ten long dashboards to leave open (in any mode each opens by its id). Each
// has three tabs, 40 tickets that unfold in place, a timer and an animation. It keeps where it is
// (rhythm.keep: its own random mark, made once per load, its tab, open ticket, scroll and timer count), so a test reads
// from outside the frame whether a page came back as it was left or loaded again. Its tab and open ticket are its place
// too (rhythm.place), which comes back only with the launcher's return mark.
const scopes={'signed-in':'a'.repeat(32),'signed-in-old':'a'.repeat(32),'signed-in-other':'b'.repeat(32)};
const waitingHtml=title=>`<style>body{margin:0;padding:16px;color:#d8eee5;background:#14252b;font:15px/1.5 system-ui}nav{display:flex;gap:8px;position:sticky;top:0;background:#14252b;padding:8px 0}button{min-height:44px;padding:0 14px;color:inherit;background:#1d353c;border:1px solid #35545c;border-radius:8px;font:inherit}[aria-selected=true]{border-color:#8dd7c0}li button{width:100%;text-align:left;margin:4px 0}ul{list-style:none;padding:0}.ticket{padding:8px 14px}i{display:inline-block;width:10px;height:10px;border-radius:5px;background:#8dd7c0;animation:pulse 1s infinite alternate}@keyframes pulse{to{opacity:.3}}</style>
<h1>${title}</h1><p><i></i> <span id="read"></span></p><nav role="tablist"></nav><ul></ul><script>
const mark=Math.random().toString(36).slice(2),tabs=['Now','Next','Later'];let tab=0,open=-1,ticks=0,drawn=false,asked=0;
const nav=document.querySelector('nav'),list=document.querySelector('ul');
const say=()=>rhythm.keep({mark,tab:tabs[tab],open,scroll:Math.round(scrollY),ticks});
function draw(){nav.innerHTML=tabs.map((t,i)=>'<button role="tab" aria-selected="'+(i===tab)+'">'+t+'</button>').join('');
list.innerHTML=Array.from({length:40},(_,i)=>'<li><button>'+tabs[tab]+' ticket '+(i+1)+'</button>'+(i===open?'<div class="ticket">'+'Made-up ticket text, open in place. '.repeat(6)+'</div>':'')+'</li>').join('');
[...nav.children].forEach((b,i)=>b.onclick=()=>{tab=i;open=-1;draw()});[...list.querySelectorAll('button')].forEach((b,i)=>b.onclick=()=>{open=open===i?-1:i;draw()});rhythm.place?.({tab,open});say()}
addEventListener('scroll',say,{passive:true});setInterval(()=>{ticks++;say()},1000);
rhythm.onData(d=>{document.getElementById('read').textContent=d.feeds.progress.entries.length+' entries, read '+d.asOf;if(!drawn){drawn=true;if(d.returning&&d.place){tab=tabs[d.place.tab]?d.place.tab:0;open=d.place.open}draw()}if(d.focus&&d.focusAsked!==asked){asked=d.focusAsked;tab=0;open=+d.focus.slice(-2)-1;draw()}})</script>`;
const waiting=Array.from({length:10},(_,i)=>({...boards[1],id:`00000000-0000-4000-8000-0000000001${String(i+1).padStart(2,'0')}`,
  title:`Waiting board ${i+1}`,feeds:[{name:'progress',kind:'log',log:'fixture',subject:'household'}],html:waitingHtml(`Waiting board ${i+1}`)}));
// Three of them that lead to one another, for a card of their own each: a foot of three buttons opens the next one, the next one
// at its fifth ticket, and a star.
const leadingId=i=>`00000000-0000-4000-8000-00000000020${i%3+1}`;
const leading=[0,1,2].map(i=>({...waiting[0],id:leadingId(i),title:`Leading board ${i+1}`,html:waitingHtml(`Leading board ${i+1}`)+
  `<style>footer{position:fixed;left:0;right:0;bottom:0;display:flex}footer button{flex:1;height:64px;padding:0}</style><footer>`+
  `<button onclick="rhythm.openStar('rhythm:dashboard:${leadingId(i+1)}')">Next</button>`+
  `<button onclick="rhythm.openStar('rhythm:dashboard:${leadingId(i+1)}','memory:memory:00000000-0000-4000-8000-000000000005')">Its ticket</button>`+
  `<button onclick="rhythm.openStar('${nodes[0].id}')">A star</button></footer>`}));

if ([...boards,olderBoard,...waiting,...leading].some(d=>!cleanDashboard({dashboard:d}))) throw new Error('Invalid fixture dashboard');

// Locked things (fixture-vault.mjs): alex's and sam's vaults, made at start by the launcher's own vault code.
const vault = await vaultFixture();

let mode='normal'; const reads={};
// Each read by its whole address too, so a test can tell a page's own read from one the launcher made ahead of it.
const addresses={};
const captures = new Map();
let gardenEdits = false;
let savedInsight = null;

const server = createServer({pfx:readFileSync(certificate),passphrase:'fixture-only'},async(req,res)=>{

  const url = new URL(req.url,'https://10.0.2.2:9443'); const path=url.pathname;

  // Compressed when asked, as the install's app server answers: the launcher's own reads ask for gzip, its pages for brotli.
  const json=(data,status=200)=>{const body=Buffer.from(JSON.stringify(data)),encoding=chosenEncoding(req.headers['accept-encoding']);
    res.writeHead(status,{'Content-Type':'application/json','Cache-Control':'no-store','Vary':'Accept-Encoding',...(encoding?{'Content-Encoding':encoding}:{})});
    res.end(encoding==='br'?brotliCompressSync(body):encoding==='gzip'?gzipSync(body):body);};

  if(path==='/__fixture/control') {
    mode=url.searchParams.get('mode')||'normal';
    if (mode === 'normal') { savedInsight=null; gardenEdits=false; }
    return json({mode});
  }

  if(path==='/__fixture/state') return json({mode,reads,addresses,captures:captures.size});
  if(path==='/__fixture/vault') return json(await vault.state(url.searchParams.get('reset')==='1'));

  // Only this loopback synthetic fixture can create a dashboard; never a real engine write.

  if(path==='/__fixture/create' && req.method==='POST') {

    let chunks=[];for await(const c of req) chunks.push(c);

    const draft=JSON.parse(Buffer.concat(chunks).toString());

    const candidate={...boards[1],id:extraId,title:draft.title,description:draft.description||'',html:draft.html,feeds:draft.feeds};

    if(!cleanDashboard({dashboard:candidate}))return json({error:'Invalid synthetic draft'},400);

    created=candidate;return json({id:created.id,version:1});

  }

  if(path==='/__fixture/reset-created' && req.method==='POST'){created=null;return json({ok:true});}

  reads[path]=(reads[path]||0)+1;
  addresses[path+url.search]=(addresses[path+url.search]||0)+1;

  if(mode==='offline') {req.socket.destroy();return;}

  if(path==='/launcher-companion.json') {

    if(mode==='old') return json({version:0});
    if(mode==='old-builtins') return json({version:1});
    // An install from before the pages' places, return mark and drawn mark.
    if(['old-pages','signed-in-old'].includes(mode)) return json({version:1,builtins:['glucose'],previewActions:true});

    if(mode==='slow') await new Promise(r=>setTimeout(r,1800));

  }

  if(mode==='denied' && path.startsWith('/api/')) return json({error:'Fixture denial'},403);
  // Something else answers at the household's address, as a front door's own sign-in page does.
  if(mode==='front-door' && path.startsWith('/api/')) {res.writeHead(200,{'Content-Type':'text/html'});return res.end('<title>Sign in</title>');}

  if(mode==='error' && path==='/launcher.html') return json({error:'Fixture failure'},503);

  {
    const answered = await vault.handle(req, path, json, fixtureOrigins.has(req.headers.origin));
    if (answered) return;
  }

  // A household that offers signing in (mode sign-in): its one code signs the phone in as a made-up person, by a cookie,
  // until the phone signs out.
  if(mode==='sign-in' && path==='/api/viewer') {
    const who=signedIn=>({available:true,required:false,person:signedIn?{id:'fixture',name:'Fixture person'}:null,screen:null});
    if(req.method!=='POST') return json(who(/(?:^|; )fixture-session=1(?:;|$)/.test(req.headers.cookie||'')));
    if(!fixtureOrigins.has(req.headers.origin)) return json({},403);
    let raw='';
    for await(const part of req) { raw+=part; if(raw.length>1000) return json({},413); }
    const body=JSON.parse(raw);
    const cookie=value=>res.setHeader('Set-Cookie',`fixture-session=${value}; Path=/; Secure; HttpOnly; SameSite=Strict`);
    if(body.op==='enrol' && body.code==='FIXT-URES-CODE') {cookie('1; Max-Age=3600');return json(who(true));}
    if(body.op==='end') {cookie('; Max-Age=0');return json({...who(false),ended:true});}
    return json({},400);
  }

  if(path==='/api/memories' && req.method==='POST') {
    if(!fixtureOrigins.has(req.headers.origin)) return json({},403);
    let raw='';
    for await(const part of req) { raw+=part; if(raw.length>16000) return json({},413); }
    const body=JSON.parse(raw);
    const project = {id:'2dcd76a0-6a1a-4d70-adc2-80af18eec701',slug:'demo-garden',name:'Demo garden',scope:'shared'};
    if(body.op==='settings') return json({available:true,ok:true,scopes:'on',person:'fixture',work:true});
    if(body.op==='projects') return json({available:true,ok:true,projects:[project]});
    if(body.op==='capture') {
      const work = body.workType === 'task' && body.project === project.slug && body.scope === project.scope;
      if ((!work && body.scope!=='private') || !body.tags?.includes('launcher-capture')) return json({},400);
      if(!captures.has(body.key)) captures.set(body.key,{id:crypto.randomUUID(),content:body.content,scope:body.scope,tags:body.tags,
        ...(work ? {project,work:{type:'task',state:'backlog'}} : {})});
      return json({available:true,ok:true,written:{id:captures.get(body.key).id}});
    }
    if(body.op==='get') {
      const memory=[...captures.values()].find(item=>item.id===body.id);
      return json({available:true,ok:Boolean(memory),memory});
    }
    return json({},400);
  }

  const signedIn=scopes[mode] ? {readScope:scopes[mode]} : {};
  if(path==='/api/instance') return json({...signedIn,name:'Emulator fixture',people:[],timezone:'UTC',mode:'live',catalogProvider:'rhythm'});

  if(path==='/api/observatory') {
    if(mode==='glucose-error')return json({error:'Synthetic glucose failure'},503);
    const data={...unavailableHealth(new Date().toISOString()),healthMode:'live'};
    if(mode.startsWith('glucose-')) {
      const observedAt=new Date(Date.now()-(mode==='glucose-stale'?31:2)*60000).toISOString();
      data.current={...data.current,status:mode==='glucose-missing'?'missing':'available',value:mode==='glucose-missing'?null:mode==='glucose-mmol'?6.8:123,
        unit:mode==='glucose-mmol'?'mmol/L':'mg/dL',provenance:{...data.current.provenance,sourceId:'fixture',observedAt}};
      data.sources=data.sources.map(s=>s.id==='glucose'?{...s,connected:true,status:'available',name:'Synthetic glucose',sampleAt:observedAt}:s);
    }
    return json(data);
  }

  if(path==='/api/graph') {

    if(mode==='graph-error') return json({error:'Synthetic graph failure'},503);

    if(mode==='graph-denied') return json({error:'Synthetic graph denial'},403);

    if(mode==='graph-slow') await new Promise(r=>setTimeout(r,1500));

    let chunks=[];for await(const c of req) chunks.push(c);

    const body=JSON.parse(Buffer.concat(chunks).toString()||'{}');

    if (mode === 'collection-private') {
      const visible = nodes.slice(1);
      if (body.operation === 'search') return json({...graph, nodes: visible.filter(n => n.title.toLowerCase().includes(String(body.value).toLowerCase())), edges: []});
      if (body.operation === 'get' || body.operation === 'content') return json(visible.find(n => n.id === body.value) ?? null);
      return json({...graph, nodes: visible, edges: graph.edges.filter(e => e.source !== nodes[0].id && e.target !== nodes[0].id)});
    }
    if (mode === 'paged-search' || mode === 'paged-search-error') {
      const results = ['Saffron notes', 'Saffron calendar'].map((title, index) => {
        const externalId = 'saffron-' + index;
        const base = nodes[index];
        return {...base, id: 'second-brain:fixture:' + externalId, title,
          provenance: {...base.provenance, recordId: externalId},
          resource: {...base.resource, content: '# ' + title + '\n\nFictional catalog record.',
            identity: {...base.resource.identity, externalId}}};
      });
      const base = results[0];
      results.push({...base, id:'rhythm:dashboard:' + olderBoard.id, title:olderBoard.title, catalogOnly:true,
        type:'record', provenance:{...base.provenance,sourceId:'rhythm',recordId:olderBoard.id},
        resource:{...base.resource,content:null,identity:{provider:'rhythm',account:'dashboard',externalId:olderBoard.id}}});
      if (body.operation === 'search' && body.value.toLowerCase() === 'saffron') {
        if (!body.cursors?.rhythm) return json({...graph, nodes: results.slice(0, 1), edges: [], nextCursor: 'o:1', issues: []});
        if (body.cursors.rhythm !== 'o:1') return json({error:'Unexpected cursor'}, 400);
        if (mode === 'paged-search-error') return json({error:'Retry this page'}, 503);
        return json({...graph, nodes: results, edges: [], nextCursor: null, issues: []});
      }
      const selected = results.find(n => n.id === body.value);
      if (selected && body.operation === 'neighbors') return json({...graph, nodes:[selected], edges:[], issues:[]});
      if (selected && ['get','content'].includes(body.operation)) return json(selected);
    }

    if(mode==='drive-preview') {
      const sheet = {...nodes[0], id:'drive:fixture:synthetic-sheet', type:'document', title:'Garden spreadsheet',
        provenance:{...nodes[0].provenance, sourceId:'drive', recordId:'synthetic-sheet'},
        resource:{...nodes[0].resource, identity:{provider:'drive',account:'fixture',externalId:'synthetic-sheet'},
          canonicalUrl:'https://docs.google.com/spreadsheets/d/synthetic-sheet/edit', content:null,
          access:{scope:'household',canRead:true,canOpen:true}}};
      return json({...graph,nodes:[...nodes,sheet]});
    }

    if(body.operation==='content') return json(nodes.find(n=>n.id===body.value)||null);

    if(mode==='missing' && body.operation==='neighbors') return json({...graph,nodes:[],edges:[]});

    if(body.operation==='search') return json({...graph,nodes:nodes.filter(n=>n.title.toLowerCase().includes(String(body.value).toLowerCase())),edges:[]});

    return json(mode==='large'?largeGraph:mode==='disconnected'?disconnectedGraph:mode==='dense'?denseGraph:mode==='hub'?hubGraph:graph);

  }

  if(path==='/api/dashboards') {

    if (mode === 'action-controls' && req.method === 'POST') {
      const chunks = [];
      for await (const chunk of req) chunks.push(chunk);
      const body = JSON.parse(Buffer.concat(chunks).toString());
      if (body.action !== 'edits' || body.id !== boards[0].id || body.version !== 1 || typeof body.allowed !== 'boolean')
        return json({ error: 'Unexpected fixture edit' }, 400);
      gardenEdits = body.allowed;
      return json({ editsAllowed: gardenEdits });
    }
    if(mode==='boards-error') return json({error:'Synthetic dashboard failure'},503);

    if(url.searchParams.has('pins')) return json({pins:[]});

    if(url.searchParams.has('cards')) return json({cards:{}});

    let board=[...boards,olderBoard,...waiting,...leading,...(created?[created]:[])].find(d=>d.id===url.searchParams.get('id'));

    if (mode === 'action-controls' && board?.id === boards[0].id)
      board = { ...board, editsAllowed: gardenEdits, writes: [{name:'garden',kind:'log',log:'garden',subject:'fixture'}] };

    if(board && mode==='preview-broken')board={...board,html:'<meta name="rhythm-launcher-preview" content="1"><script>rhythm.onData(()=>{throw Error("Synthetic broken renderer")})</script>'};

    if(url.searchParams.has('data')&&board) {

      if(mode==='preview-error')return json({error:'Synthetic feed failure'},503);

      if(mode==='t3-links'&&board.id===extraId)return json({asOf:now,dashboard:{id:board.id,version:1},feeds:{agents:t3Sessions}});

      const feed=feedFor(waiting.includes(board)||leading.includes(board)?boards[0]:board);

      return json({...signedIn,asOf:scopes[mode]?new Date().toISOString():now,dashboard:{id:board.id,version:1},feeds:{progress:mode==='preview-absent'?{...feed,rows:undefined,entries:undefined,text:undefined}:mode==='preview-denied'?{...feed,status:'unavailable'}:feed}});

    }

    if(url.searchParams.has('id')) return json({...signedIn,dashboard:board||null});

    return json({dashboards:[...boards,...(scopes[mode]?waiting:[]),...(created?[created]:[])]});

  }

  if(path==='/api/insights') {
    if(mode==='insight-error') return json({error:'Synthetic unavailable'},503);
    if(mode==='insight-slow') await new Promise(r=>setTimeout(r,1800));
    const generatedAt=new Date(Date.now()-(mode==='insight-old'?4*86400000:0)).toISOString();
    const insight={id:'fixture-daily',kind:'discovery',title:mode==='insight-long'?'A little time outside can make room for the next chapter in your garden plan':'A small window for your garden',
      summary:'Your synthetic garden plan and weekend walk share a quiet morning.',
      whyItMatters:'This fixture tests the real insight contract without household data.',
      nextStep:'Look at the plan when you have a moment.',points:[{text:'Synthetic source observation.',type:'observed'}],
      evidenceLevel:'weak',limitations:'Synthetic test data only.',stars:[],sources:[{kind:'record',title:'Synthetic garden plan',retrievedAt:generatedAt}],
      generatedBy:'fixture',generatedAt,sourcesAsOf:generatedAt,supersedes:null,
      status:mode==='insight-dismissed'?'dismissed':'new',feedback:null,createdAt:generatedAt,updatedAt:generatedAt};
    if (req.method === 'POST') {
      if (mode === 'insight-feedback-error') return json({error:'Synthetic save failure'},502);
      if (!fixtureOrigins.has(req.headers.origin)) return json({error:'Unexpected origin'},403);
      let body='';
      for await (const chunk of req) { body+=chunk; if (body.length>8192) return json({},413); }
      let input;
      try { input=feedbackInput(JSON.parse(body)); } catch { return json({},400); }
      if (!input || input.id !== insight.id) return json({},400);
      savedInsight=applyFeedback(insight,input.value,input);
      return json(savedInsight);
    }
    return json({insights:mode==='insight-empty'?[]:[savedInsight ?? insight],runs:[]});
  }

  if(path==='/api/screens') return json({available:false});

  if(path==='/api/connections' && req.method==='GET' && mode==='t3-links') return json(t3Connections);

  if(path.startsWith('/api/')) return json({available:false});

  const file=resolve(root,'.'+(path==='/'?'/index.html':decodeURIComponent(path)));

  if(!file.startsWith(resolve(root)+sep)) return json({},403);

  try {

    if(!statSync(file).isFile()) return json({},404);

    // Every other file is served by the app's own server code, with its caching and compression
    // (hashed assets immutable, compressed when asked), so the launcher meets what an install sends.
    if(extname(file)!=='.html') return await serveStatic(req,res,realRoot,path);

    // A page that never says it has drawn (launcherDrawn.ts): an install's from before the mark, or a broken one.
    const neverDrawn = ['old-pages','never-drawn'].includes(mode)
      ? `new MutationObserver(()=>document.documentElement.removeAttribute('data-rhythm-drawn')).observe(document.documentElement,{attributeFilter:['data-rhythm-drawn']});` : '';
    // A page keeps the install's no-cache, with an error hook the tests read.
    res.writeHead(200,{'Content-Type':'text/html; charset=utf-8','Cache-Control':'no-cache','X-Content-Type-Options':'nosniff'});

    res.end(readFileSync(file).toString().replace('<head>', `<head><script>window.addEventListener('error',e=>document.documentElement.dataset.fixtureError=e.message);window.addEventListener('unhandledrejection',e=>document.documentElement.dataset.fixtureError=String(e.reason));${neverDrawn}</script>`));

  }catch {if(!res.headersSent)json({},404);else res.destroy();}

});

const port=Number(process.env.FIXTURE_PORT || 9443);
const fixtureOrigins = new Set(['https://10.0.2.2:' + port, 'https://127.0.0.1:' + port]);

if(![9443,9444,9445,9446].includes(port)) throw new Error('Fixture port must be 9443 to 9446');

server.listen(port,'127.0.0.1',()=>console.log(`Fixture HTTPS companion listening on loopback port ${port}. No household data.`));

