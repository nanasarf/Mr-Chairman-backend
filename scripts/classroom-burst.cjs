// Linux/macOS, non-root. Requires Node 22+, pg, .NET 10 and initdb/pg_ctl on PATH.
// From the backend root: dotnet build src/SimulationPlatform.Api
// npm install --prefix /tmp/chairman-tools pg@8
// NODE_PATH=/tmp/chairman-tools/node_modules node scripts/classroom-burst.cjs 30
// Starts a local API and disposable PostgreSQL cluster. No target URL or existing DB accepted.
const assert = require('node:assert/strict')
const { spawn, execFileSync } = require('node:child_process')
const fs = require('node:fs')
const { join, resolve } = require('node:path')
const { tmpdir } = require('node:os')
const { randomBytes, randomUUID } = require('node:crypto')
const { createServer } = require('node:net')
const { setTimeout: sleep } = require('node:timers/promises')
const { Client } = require('pg')

const size = Number(process.argv[2] ?? 30)
assert(Number.isInteger(size) && size >= 3 && size <= 80)
const host = '127.0.0.1'
const apiDir = resolve(__dirname, '../src/SimulationPlatform.Api')
const dll = join(apiDir,'bin/Debug/net10.0/SimulationPlatform.Api.dll')
assert(fs.existsSync(dll), 'Build the API first')
async function port() {
  const server = createServer()
  return new Promise((ok, fail) => {
    server.once('error', fail).listen(0, host, () => {
      const n = server.address().port
      server.close(() => ok(n))
    })
  })
}

async function main() {
  const root = fs.mkdtempSync(join(tmpdir(), 'chairman-'))
  const dir = join(root, 'data'), pw = join(root,'pw')
  const secret = randomBytes(24).toString('hex')
  let started = false, child, db
  try {
    fs.writeFileSync(pw, secret+'\n',{mode:0o600})
    execFileSync('initdb',['-D',dir,'--pwfile='+pw,'-A','scram-sha-256','-U','postgres','-E','UTF8','--locale=C'])
    const sql = await port()
    execFileSync('pg_ctl',['-D',dir,'-l',join(root,'pg.log'),'-o',"-k '' -h 127.0.0.1 -p "+sql,'-w','start'])
    started = true
    const url = 'http://'+host+':'+await port()
    child = spawn('dotnet',[dll,'--urls',url],{cwd:apiDir,stdio:'inherit',env:{
      PATH:process.env.PATH, HOME:root, DOTNET_ROOT:process.env.DOTNET_ROOT,
      DOTNET_PROCESSOR_COUNT:process.env.DOTNET_PROCESSOR_COUNT,
      ConnectionStrings__Platform:'Host='+host+';Port='+sql+';Database=postgres;Username=postgres;Password='+secret,
      Authentication__Jwt__Issuer:'LocalTest', Authentication__Jwt__Audience:'LocalTest',
      Authentication__Jwt__SigningKey:randomBytes(32).toString('hex'),
      Logging__LogLevel__Default:'Critical'
    }})
    for(let i=0;;i++) {
      assert(child.exitCode===null && i<240,'API did not become ready')
      if(await fetch(url+'/health/ready',{signal:AbortSignal.timeout(5000)}).then(r=>r.ok,()=>false))break
      await sleep(500)
    }
    db = new Client({host,port:sql,user:'postgres',database:'postgres',password:secret})
    await db.connect()
    await exercise(url+'/api/v1',db)
  } finally {
    if(child && child.exitCode===null) child.kill()
    await db?.end()
    if(started) execFileSync('pg_ctl',['-D',dir,'-m','fast','-w','stop'])
    fs.rmSync(root,{recursive:true,force:true})
  }
}

async function exercise(api,db) {
  const password = 'Mc!9'+randomUUID()
  const timings = new Map()
  async function request(actor,path,body,status=200,method=body?'POST':'GET',label) {
    const start = performance.now()
    const r = await fetch(api+path,{method,redirect:'error',signal:AbortSignal.timeout(60000),
      headers:{'Content-Type':'application/json',...(actor?{Authorization:'Bearer '+actor.accessToken}:{})},
      body:body?JSON.stringify(body):undefined})
    const data = await r.text()
    assert.equal(r.status,status,method+' '+path+' returned '+r.status+', expected '+status)
    if(label) {
      if(!timings.has(label))timings.set(label,[])
      timings.get(label).push(performance.now()-start)
    }
    return data && r.ok ? JSON.parse(data) : null
  }
  const email = i => 'test'+i+'@audit.invalid'
  const seats = Array.from({length:size},(_,i)=>i)
  const all = fn => Promise.all(seats.map(fn))
  const register = i => request(null,'/auth/register',{email:email(i),password},201)
  const login = i => request(null,'/auth/login',{email:email(i),password})
  await register(size)
  const promoted = await db.query(`INSERT INTO identity.user_roles ("UserId","RoleId")
    SELECT u."Id",r."Id" FROM identity.users u CROSS JOIN identity.roles r
    WHERE u."Email"=$1 AND r."Name"='Instructor'`,[email(size)])
  assert.equal(promoted.rowCount,1)
  const prof = await login(size)
  const course = await request(prof,'/courses',{name:'Economics',code:'ECON204'},201)
  const room = await request(prof,'/courses/'+course.id+'/classrooms',{name:'Burst'},201)
  const base = '/classrooms/'+room.id, episode = '/chairman/2007/'+room.id
  const {joinCode} = await request(prof,base+'/join-code')
  await all(register)
  let users = await all(login)
  const ids = new Map((await db.query('SELECT "Id","Email" FROM identity.users')).rows.map(u=>[u.Email,u.Id]))
  const joins = await all(i=>request(users[i],'/classroom-join-requests',{code:joinCode},202,'POST','join'))
  await all(i=>request(prof,base+'/join-requests/'+joins[i].requestId+'/approve',{}))
  console.log(size,'students enrolled')
  const assign = (enabled,finished=false)=>request(prof,episode+'/assignment',{enabled,finished},200,'PUT')
  const results = ()=>request(prof,episode+'/results')
  const mine = i=>request(users[i],episode+'/mine',null,200,'GET','read')
  await assign(true)
  const {rules} = await mine(0)
  const ballot = (i,n)=>({meeting:n,move:[-50,-25,0,25][(i+n)%4],forecast:(i+n)%3,
    concern:n===1?null:i%3,liveBp:n===2?25:0,rules})
  const vote = (i,n,override={},status=200)=>request(users[i],episode+'/votes',
    {...ballot(i,n),...override},status,'POST',status===200?'vote':'rejection')
  const shock = {meeting:2,bp:25,rules}
  await Promise.all([all(i=>vote(i,1)),all(i=>vote(i,1)),all(mine)])
  const first = await results()
  assert.equal(first.votes.length,size)
  assert.deepEqual(first.scores,{})
  await all(i=>vote(i,1,{forecast:i%3},409))
  await assign(false)
  await all(i=>vote(i,2,{},403))
  await assign(true)
  await request(prof,episode+'/shocks',shock)
  await all(i=>vote(i,2,{liveBp:0},409))
  // Discard all old sessions and read each saved position using fresh credentials.
  users = await all(login)
  for(const [i,s] of (await all(mine)).entries()){
    assert.equal(s.votes.length,1)
    assert.equal(s.votes[0].student,ids.get(email(i)))
    assert.equal(s.live[2],25)
  }
  console.log('Duplicate, conflict, pause, shock and fresh login checks passed')
  // Drop each response body after the server has committed. No connection reuse.
  const loseReceipt = i => new Promise((ok,fail)=>{
    const req = require('node:http').request(api+episode+'/votes',{
      method:'POST',agent:false,signal:AbortSignal.timeout(60000),
      headers:{Authorization:'Bearer '+users[i].accessToken,'Content-Type':'application/json'}
    },res=>{
      res.destroy()
      if(res.statusCode!==200)fail(Error('Unexpected vote status '+res.statusCode))
      else ok()
    })
    req.on('error',fail)
    req.end(JSON.stringify(ballot(i,2)))
  })
  await Promise.all([all(loseReceipt),all(mine)])
  const recovered = await all(mine)
  for(const state of recovered)assert.equal(state.votes.length,2)
  await all(i=>vote(i,2))
  console.log('Lost receipts recovered and retried')
  await request(prof,episode+'/shocks',{...shock,bp:50},409)
  // Pause during the final burst. Accepted ballots must survive, rejected
  // ballots must be absent. Complete only the outstanding seats after resume.
  const closingVote = async i => {
    const r = await fetch(api+episode+'/votes',{method:'POST',redirect:'error',
      signal:AbortSignal.timeout(60000),headers:{Authorization:'Bearer '+users[i].accessToken,
        'Content-Type':'application/json'},body:JSON.stringify(ballot(i,3))})
    await r.text()
    assert([200,403].includes(r.status),'Unexpected pause race status '+r.status)
    return r.status===200
  }
  const split = Math.floor(size/2)
  const early = seats.slice(0,split).map(closingVote)
  const pause = assign(false)
  const accepted = await Promise.all([...early,...seats.slice(split).map(closingVote)])
  await pause
  const snapshot = await results()
  assert.equal(snapshot.enabled,false)
  assert.equal(snapshot.votes.length,2*size+accepted.filter(Boolean).length)
  for(const i of seats){
    const id=ids.get(email(i))
    assert.equal(snapshot.votes.some(v=>v.student===id && v.meeting===3),accepted[i])
    assert.equal(Object.hasOwn(snapshot.scores,id),accepted[i])
  }
  console.log('Pause race:',accepted.filter(Boolean).length,'accepted,',accepted.filter(x=>!x).length,'paused')
  await assign(true)
  await all(i=>accepted[i]?null:vote(i,3))
  await assign(false,true)
  await all(i=>vote(i,3,{},403))
  const report = await results()
  assert.equal(report.finished,true)
  assert.equal(report.votes.length,size*3)
  assert.equal(Object.keys(report.scores).length,size)
  for(const [i,s] of (await all(mine)).entries()){
    const id = ids.get(email(i))
    assert.equal(s.finished,true)
    assert.equal(s.votes.length,3)
    assert.deepEqual(report.votes.filter(v=>v.student===id),s.votes)
    let target=525,loan=725,score=0
    for(const n of [1,2,3]) {
      const {move,forecast,concern} = ballot(i,n)
      assert.deepEqual(s.votes[n-1],{student:id,meeting:n,move,forecast,concern,purchases:null})
      const next = target+move/2+[225,250,250][n-1]
      if(Math.sign(next-loan)+1===forecast)score++
      target+=move
      loan=next
    }
    assert.equal(s.score,score)
    assert.equal(report.scores[id],score)
  }
  console.log(report.votes.length,'votes and',size,'scores reconciled')
  for(const [label,t] of timings){
    t.sort((a,b)=>a-b)
    const p = q=>Math.round(t[Math.ceil(t.length*q)-1])
    console.log(label,t.length,'requests, ms p50/p95/max',p(.5),p(.95),p(1))
  }
}
main().catch(err=>{console.error(err);process.exitCode=1})
