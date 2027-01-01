// End-to-end test with a real CLI, temporary database and HTTP client. Node 20+.
import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createInterface } from 'node:readline';
import { once } from 'node:events';

const [, , cli, binary] = process.argv;
const dir = mkdtempSync(join(tmpdir(), 'connect-'));
const db = join(dir, 'test.sqlite');
const origin = 'http://127.0.0.1:8787';
const resource = origin + '/mcp';
const redirect_uri = 'http://127.0.0.1:9999/callback';
const local = (...args) => JSON.parse(execFileSync(cli, ['--store', db, ...args]));
const json = body => ({method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify(body)});
const post = (path, data) => fetch(origin + path, {method:'POST', redirect:'manual',
    headers:{Origin:origin}, body:new URLSearchParams(data)});
let server, lines;
async function login(keys, badVerifier = false) {
    server.stdin.write('pair ' + keys + '\n');
    const [, id, secret] = (await lines.next()).value.match(/^Grant ([\w-]+) for .*: (\S+)$/);
    const code_verifier = randomBytes(32).toString('base64url');
    const code_challenge = createHash('sha256').update(code_verifier).digest('base64url');
    const client_id = 'connect';
    const query = new URLSearchParams({client_id, redirect_uri, resource, code_challenge,
        state:'check&state', response_type:'code', code_challenge_method:'S256'});
    const page = await fetch(origin + '/authorize?' + query);
    const nonce = (await page.text()).match(/name="nonce" value="([^"]+)"/)[1];
    const approved = await post('/authorize', {nonce,secret});
    assert.equal(approved.status,303);
    const url = new URL(approved.headers.get('location'));
    assert.equal(url.searchParams.get('state'),'check&state');
    const exchange = {code:url.searchParams.get('code'), grant_type:'authorization_code',
        client_id, redirect_uri, resource, code_verifier:badVerifier ? 'x'.repeat(43) : code_verifier};
    const result = await post('/token', exchange);
    assert.equal(result.status,badVerifier ? 400 : 200);
    assert.equal((await post('/token',exchange)).status,400);
    return {id, token:(await result.json()).access_token};
}

async function rpc(grant,method,params={},status=200) {
    const opts = json({jsonrpc:'2.0',id:1,method,params});
    if (grant) opts.headers.Authorization = 'Bearer ' + grant.token;
    const response = await fetch(resource,opts);
    assert.equal(response.status,status);
    if (status===200) return response.json();
}
async function call(g,name,args,ok=true) {
    const {result} = await rpc(g,'tools/call',{name,arguments:args});
    assert.equal(result.isError,!ok,name);
    if (ok) return JSON.parse(result.content[0].text);
}

try {
    writeFileSync(db,'');
    local('import','../sample-data.json');
    server = spawn(binary,[db,origin,redirect_uri],{stdio:['pipe','pipe','inherit']});
    lines = createInterface({input:server.stdout})[Symbol.asyncIterator]();
    assert.match((await lines.next()).value,/^MCP /);
    await rpc(null,'initialize',{},401);
    assert.equal((await (await fetch(origin+'/.well-known/oauth-protected-resource/mcp')).json()).resource,resource);
    assert.equal((await fetch(origin+'/register',json({redirect_uris:['https://example.org/']}))).status,400);
    assert.equal((await fetch(origin+'/register',json({redirect_uris:[redirect_uri]}))).status,201);
    await login('OB',true);
    const reader = await login('OB');
    const writer = await login('OB:write WEB');
    const other = await login('OB:write');
    assert.equal((await rpc(reader,'initialize')).result.serverInfo.name,'openboard-connect');
    assert.equal((await rpc(reader,'tools/list')).result.tools.length,3);
    assert.equal((await rpc(reader,'tools/call',{name:'create_task'})).error.code,-32602);
    assert.equal((await call(reader,'list_projects',{})).length,1);
    await call(reader,'list_tasks',{project:'WEB'},false);
    await call(writer,'create_task',{project:'WEB',title:'Denied'},false);
    await call(writer,'set_status',{id:'HOME-1',status:'done'},false);
    await call(writer,'claim_task',{id:'OB-1',force:true},false);
    const {id} = await call(writer,'create_task',{project:'OB',title:'Connect test',priority:'high'});
    assert.equal((await call(writer,'claim_task',{id})).status,'doing');
    await call(other,'release_task',{id},false);
    await call(other,'set_status',{id,status:'done'},false);
    assert.equal('agent_claim' in await call(reader,'get_task',{id}),false);
    await call(writer,'release_task',{id});
    await call(writer,'claim_task',{id});
    await call(writer,'append_notes',{id,text:'PR ready'});
    await call(writer,'set_status',{id,status:'done'});
    const task = local('show',id);
    assert.equal(task.status,'done');
    assert.equal(task.priority,'high');
    assert.equal(task.notes,'PR ready');
    server.stdin.write('revoke '+writer.id+'\n');
    await lines.next();
    await rpc(writer,'tools/list',{},401);
    assert.ok((await call(reader,'list_tasks',{project:'OB'})).length);
    local('project-edit','OB','--key','OLD');
    local('project-add','Unrelated','--key','OB');
    await call(reader,'list_tasks',{project:'OB'},false);
    assert.ok((await call(reader,'list_tasks',{project:'OLD'})).length);
    console.log('OAuth, MCP permissions, task lifecycle, revocation and CLI verification passed');
} finally {
    if (server?.pid && server.exitCode===null) {
        const exit = once(server,'exit');
        server.stdin.end('stop\n');
        await exit;
    }
    rmSync(dir,{recursive:true,force:true});
}
