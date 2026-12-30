// Windows package integration test. Input must be a clean distribution, not an installation.
// All writes, synthetic credentials, child processes and SQLite files stay in a temporary copy.
import assert from 'node:assert/strict'
import {createHash,createPrivateKey,createPublicKey,hkdfSync,randomBytes,scryptSync} from 'node:crypto'
import {spawn,spawnSync} from 'node:child_process'
import {once} from 'node:events'
import fs from 'node:fs'
import {createRequire} from 'node:module'
import net from 'node:net'
import http from 'node:http'
import path from 'node:path'
import {createInterface} from 'node:readline'
import {pathToFileURL} from 'node:url'
import {setTimeout as delay} from 'node:timers/promises'
import {exerciseRecovery} from './tests/recovery.mjs'

const base = fs.realpathSync(process.argv[2]), scratch = fs.realpathSync(process.argv[3])
assert(process.platform==='win32' && process.arch==='x64')
for(const dir of ['config','data','logs']) assert(!fs.existsSync(path.join(base,dir)))
assert(fs.existsSync(path.join(base,'core/portable/Device.exe')))
assert(!scratch.toLowerCase().startsWith(base.toLowerCase()+'\\'))
const work = fs.mkdtempSync(path.join(scratch,'pictelier-qa-'))
const live = new Set(), random=()=>randomBytes(32).toString('hex')
const secret=random(), pass=random(), changed=random()+'🎨'.repeat(510)
const sha=x=>createHash('sha256').update(x).digest('hex')
const local='127.0.0.1'
const lockedPort = async()=>{const s=net.createServer().listen(0,local);await once(s,'listening');return s}
async function freePort(){const s=await lockedPort(), p=s.address().port;await new Promise(done=>s.close(done));return p}
const origin=p=>`http://${local}:${p}`
async function request(url,init={},expected=200){
  const parsed=new URL(url);assert(parsed.hostname===local && parsed.protocol==='http:' && parsed.port)
  const response=await fetch(url,{...init,redirect:'error',signal:AbortSignal.timeout(65000)})
  if(response.status!==expected){
    const safe=parsed.pathname==='/api/settings'?(await response.json().catch(()=>({}))).message:''
    throw Error(`${parsed.pathname}: HTTP ${response.status}, expected ${expected}. ${safe||''}`)
  }
  return response
}
const get=async(url,headers,expect)=> (await request(url,{headers},expect)).json()
const post=(url,data,headers,expect)=>request(url,{method:'POST',headers:{'content-type':'application/json',...headers},body:JSON.stringify(data)},expect)
const read=panel=>panel('read',{})
const save=async(panel,view,fields,currentPassword='',options={},expect=200)=>panel('save',{
  revision:view.revision,currentPassword,rotateIdentity:false,confirmDataChange:false,newCode:view.first?random():'',...options,
  config:{...view.config,ADMIN_PASSWORD:'',APP_SECRET:'',...fields}
},expect)
const login=async(api,password,expect)=>{
  const result=await post(api+'/auth/admin/login',{password},{},expect)
  await result.arrayBuffer();return {cookie:result.headers.get('set-cookie')?.split(';')[0]||''}
}
const grants=(api,auth,expect)=>get(api+'/admin/instance-sync/grants',auth,expect)
function pipeRequest([pipe,token],path,auth,expected=200){
  return new Promise((resolve,reject)=>{
    http.get({socketPath:'\\\\.\\pipe\\'+pipe,path,agent:false,headers:{...auth,'x-pictelier-desktop':token},signal:AbortSignal.timeout(10000)},res=>{
      let data='';res.setEncoding('utf8');res.on('data',s=>data+=s);res.on('error',reject)
      res.on('end',()=>{try{assert.equal(res.statusCode,expected,path);resolve(JSON.parse(data))}catch(e){reject(e)}})
    }).on('error',reject)
  })
}
// Link only immutable payloads between disposable copies, never to the release.
const templates=path.join(work,'payload')
function copy(name){
  const dir=path.join(work,name)
  fs.cpSync(base,dir,{recursive:true,filter(file){
    const rel=path.relative(base,file)
    if(!/^(?:licenses[\\/]|core[\\/](?:desktop[\\/]|node\.exe$|ffmpeg\.exe$))/.test(rel)||!fs.statSync(file).isFile())return true
    const isolated=path.join(templates,rel)
    if(!fs.existsSync(isolated)){
      fs.mkdirSync(path.dirname(isolated),{recursive:true});fs.copyFileSync(file,isolated,fs.constants.COPYFILE_EXCL)
    }
    fs.linkSync(isolated,path.join(dir,rel));return false
  }})
  return dir
}
async function dualStack(){
  const peers=new Set()
  // A short-lived TCP probe only. Never serve HTTP, credentials or files on a wildcard.
  const probe=net.createServer({pauseOnConnect:true},socket=>{
    if(['::1','::ffff:127.0.0.1'].includes(socket.remoteAddress))peers.add(socket.remoteAddress)
    socket.destroy()
  })
  probe.listen({host:'::',port:0,exclusive:true,ipv6Only:false})
  await once(probe,'listening')
  try {
    for(const host of [local,'::1']){
      const socket=net.connect({host,port:probe.address().port,signal:AbortSignal.timeout(3000)})
      await once(socket,'close')
    }
    assert.equal(peers.size,2)
  }finally{await new Promise(resolve=>probe.close(resolve))}
  console.log('PASS IPv4-mapped loopback and IPv6 loopback on one dual-stack TCP port')
}
function launch(dir,mode='boot') {
  const core=path.join(dir,'core'), p=spawn(path.join(core,'node.exe'),['portable/manager.mjs'],{
    cwd:core,stdio:['pipe','pipe','pipe'],windowsHide:true,env:{SystemRoot:process.env.SystemRoot,WINDIR:process.env.WINDIR,
      PATH:path.join(process.env.SystemRoot,'System32'),TEMP:work,TMP:work,USERPROFILE:process.env.USERPROFILE}
  })
  live.add(p);const closed=once(p,'close').then(([code])=>{live.delete(p);return code})
  const lines=[],send=cmd=>p.stdin.write(cmd+'\n'),limits=[]
  let channel=[]
  let stderr=false;p.stderr.on('data',()=>{stderr=true});p.stdin.on('error',()=>{})
  createInterface({input:p.stdout}).on('line',line=>{
    const [name,...args]=line.split('\t')
    if(name==='limits'){limits.push(args.join('/'));send('limit-ok')}
    else if(name==='config') channel=args.slice(1,3)
    else lines.push({name,args})
  })
  async function next(name,state){
    const deadline=Date.now()+22000
    while(Date.now()<deadline){
      const index=lines.findIndex(m=>m.name===name&&(!state||m.args[0]===state))
      if(index!==-1)return lines.splice(index,1)[0].args
      const failed=lines.find(m=>m.name==='fatal'||m.name==='state'&&m.args[0]==='error')
      if(failed || p.exitCode!==null)throw Error(`Manager stopped: ${failed?.args.at(-1)??p.exitCode}, stderr=${stderr}`)
      await delay(25)
    }
    throw Error('No manager response for '+name)
  }
  send(mode)
  async function rpc(op,body,expected=200){
    const id=random().slice(0,32);send(['rpc',id,op,JSON.stringify(body)].join('\t'))
    const [,status,data]=await next('answer',id);const result=JSON.parse(data)
    assert.equal(+status,expected,`${op}: ${status} ${result.message||''}`);return result
  }
  return {closed,send,limits,next,channel:()=>channel,panel:async(cmd='settings')=>{if(cmd)send(cmd);await next('setup');return rpc},
    exit:async()=>{send('exit');await next('bye');assert.equal(await closed,0)}}
}
function useDB(root,fn){
  const Database=createRequire(path.join(root,'core/server/package.json'))('better-sqlite3')
  const db=new Database(path.join(root,'data/app.db'),{fileMustExist:true})
  try{return fn(db)}finally{db.close()}
}
function verifyIdentity(dir,fp){
  const record=useDB(dir,db=>JSON.parse(db.prepare("SELECT value_json FROM app_settings WHERE key='instance_sync_identity'").get().value_json))
  const [version,sum,box]=record.split(':');assert(version==='win4'&&sha(box)===sum)
  const result=spawnSync(path.join(dir,'core/portable/Device.exe'),['open'],{input:box+'\n',windowsHide:true,timeout:12000})
  assert.equal(result.status,0);const material=Buffer.from(result.stdout.toString().trim(),'base64');assert.equal(material.length,48)
  function derive(key,salt=material.subarray(32)){
    const digest=scryptSync(key,salt,32,{N:32768,r:8,p:1,maxmem:67108864})
    const seed=Buffer.from(hkdfSync('sha256',material.subarray(0,32),digest,'pictelier/portable/ed25519/v1',32))
    const privateKey=createPrivateKey({key:Buffer.concat([Buffer.from('302e020100300506032b657004220420','hex'),seed]),format:'der',type:'pkcs8'})
    const full=sha(createPublicKey(privateKey).export({type:'spki',format:'der'}));return full.slice(0,8)+'…'+full.slice(-8)
  }
  assert.equal(derive(secret),fp);assert.notEqual(derive(random()),fp);assert.notEqual(derive(secret,randomBytes(16)),fp)
  material.fill(0)
}
async function media(dir){
  const core=path.join(dir,'core'),ffmpeg=path.join(core,'ffmpeg.exe'),video=path.join(work,'合成 视频.mp4')
  const sharp=createRequire(path.join(core,'server/package.json'))('sharp')
  const run=spawnSync(ffmpeg,['-hide_banner','-loglevel','error','-f','lavfi','-i','testsrc2=size=320x180:rate=25','-t','1','-c:v','libopenh264',video],{windowsHide:true,timeout:15000})
  assert.equal(run.status,0,'H.264 synthetic clip')
  process.env.FFMPEG_PATH=ffmpeg
  const {generateVideoPoster}=await import(pathToFileURL(path.join(core,'server/dist/lib/videoApi.js')))
  await generateVideoPoster(video,path.join(work,'封面'))
  const jpeg=await sharp(path.join(work,'封面/output-1.jpg')).metadata();assert.equal(jpeg.format,'jpeg');assert(jpeg.width>0)
  return sharp({create:{width:48,height:32,channels:3,background:'#14477f'}}).png().toBuffer()
}
function insertWork(root,bytes){
  const rel='outputs/qa/output.png', file=path.join(root,'data/media',rel)
  fs.mkdirSync(path.dirname(file),{recursive:true});fs.writeFileSync(file,bytes)
  useDB(root,db=>{
    db.exec("INSERT INTO tasks(id,prompt,status,progress_percent,current_step,params_json,created_at,updated_at,owner_kind) VALUES ('qa','synthetic','succeeded',100,'succeeded','{}','2026-01-01','2026-01-01','admin')")
    db.prepare("INSERT INTO task_images(id,task_id,kind,file_path,mime_type,bytes,sha256,created_at,sort_order) VALUES('qa-image','qa','output',?,'image/png',?,?,'2026-01-01',0)").run(rel,bytes.length,sha(bytes))
  })
}
async function imageCheck(url,auth,bytes){
  const response=await request(url+'/m/media/outputs/qa/output.png',{headers:auth})
  assert.equal(sha(Buffer.from(await response.arrayBuffer())),sha(bytes))
}
async function homeCheck(url,assets){
  const text=await (await request(url)).text();assert(text.includes('app-base-path'))
  for(const suffix of ['sw.js','manifest.webmanifest','agent.md','pwa-icon-192.png'])await (await request(url+suffix)).arrayBuffer()
  const js=text.match(/src="([^"]+\.js)"/)[1];assert(js.startsWith(assets))
  const script=await (await request(new URL(js,url))).text();assert(!script.includes('/api/admin/portable/'))
}
async function syncStatus(home,configuredPath,sourceEnabled){
  const discovery=await request(home,{method:'HEAD'})
  assert.equal(discovery.headers.get('x-pictelier-sync-enabled'),sourceEnabled?'yes':'no')
  assert.equal(discovery.headers.get('x-pictelier-sync-path'),null)
  assert.match(discovery.headers.get('cache-control')||'',/\bno-store\b/i)
  // Only the fixture knows this path. An anonymous GET must not reveal the channel or its state.
  const hidden=await request(new URL(configuredPath,home),{headers:{accept:'text/html'}},404)
  assert.match(hidden.headers.get('content-type')||'',/^text\/html\b/i)
  assert.equal(hidden.headers.get('x-pictelier-sync-path'),null)
  assert.equal(hidden.headers.get('x-pictelier-sync-enabled'),null)
  const html=await hidden.text()
  assert.match(html,/<h1>\s*404 Not Found\s*<\/h1>/i)
  assert.match(html,/\bnginx\b/i)
  assert.doesNotMatch(html,/sourceEnabled|syncserver|pictelier/i)
}
async function checkSource(admin,address,auth,sourceEnabled){
  const response=await post(admin+'check',{address},auth)
  assert.equal(response.headers.get('x-pictelier-sync-path'),null)
  assert.deepEqual(await response.json(),{sourceEnabled})
}
async function checkExitDuringUpload(instance,panel,api,auth,png) {
  const boundary='qa-'+random(), endpoint=new URL(api+'/tasks')
  assert(endpoint.hostname===local && endpoint.port && endpoint.port!=='8787')
  const upload=http.request(endpoint,{method:'POST',agent:false,signal:AbortSignal.timeout(18000),
    headers:{...auth,'content-type':'multipart/form-data; boundary='+boundary}})
  const response=once(upload,'response')
  response.catch(()=>{})
  try {
    upload.write(`--${boundary}\r\nContent-Disposition: form-data; name="input"; filename="test.png"\r\nContent-Type: image/png\r\n\r\n`)
    upload.write(png)
    const deadline=Date.now()+6000
    while((await get(api+'/admin/operations',auth)).uploading!==1){
      assert(Date.now()<deadline,'missing active multipart submission');await delay(40)
    }
    const activity=await panel('exitIfIdle',{})
    assert(activity.busy && activity.uploading===1 && !activity.stopping)
    assert.deepEqual(Object.keys(activity).sort(),['busy','exporting','maintenance','queued','running','uploading','writing'])
    instance.send('exit')
    assert.match((await instance.next('notice'))[0],/上传/)
    assert((await read(panel)).running)
    // No prompt: the intact original connection must return a normal validation
    // response without ever dispatching the upload to a provider.
    upload.end(`\r\n--${boundary}--\r\n`)
    const [res]=await response;let text='';for await(const chunk of res)text+=chunk
    assert.equal(res.statusCode,400);assert.match(text,/提示词不能为空/)
    const after=await get(api+'/admin/operations',auth)
    assert(!after.paused && !after.uploading)
    console.log('PASS active web upload: private manual exit reports counts, updater defers, original request survives and intake stays enabled')
  } finally {upload.destroy()}
}
const main=async()=>{
  await dualStack()
  let dir=copy('绘坊 A');const img=await media(dir)
  console.log('PASS bundled Sharp + FFmpeg via application poster generator, Chinese path')
  let a=launch(dir),panel=await a.panel(''),view=await read(panel)
  assert(view.first && !view.running && view.config.WEB_ENABLED && Object.keys(view.config).length===27)
  assert.equal(view.config.SYNCSERVER_BASE_PATH,'')
  assert(!fs.existsSync(path.join(dir,'core/portable/ui')))
  assert.equal(view.config.APP_DATA_DIR,'.\\data');assert.equal(view.config.HOST,'0.0.0.0');assert.equal(view.config.APP_PORT,8787)
  const duplicate=launch(dir);await duplicate.next('fatal');assert.notEqual(await duplicate.closed,0)
  const p1=await freePort(), url1=origin(p1), api1=url1+'/api'
  const first={HOST:local,APP_PORT:p1,APP_SECRET:secret,ADMIN_PASSWORD:pass,INSTANCE_NAME:'验收实例 A'}
  await save(panel,view,{...first,APP_BASE_PATH:'bad path'},'',{},400)
  await save(panel,view,{...first,SYNCSERVER_BASE_PATH:'bad//path'},'',{},400)
  await save(panel,view,{...first,APP_BASE_PATH:'sync/syncserver/page',SYNCSERVER_BASE_PATH:'sync'},'',{},400)
  await save(panel,view,{...first,APP_DATA_DIR:'.\\LiCeNsEs\\data'},'',{},400)
  assert(!(fs.existsSync(path.join(dir,'config/portable.json'))))
  const firstCode=random()
  assert.equal((await save(panel,view,first,'',{newCode:firstCode})).appUrl,url1+'/')
  await save(panel,view,first,'',{},409);await homeCheck(url1+'/','/assets/')
  await syncStatus(url1+'/','/syncserver',false)
  assert((await get(url1+'/health')).ok);assert(a.limits.includes('1536/128'))
  for(const name of ['app.db','media','backups'])assert(fs.existsSync(path.join(dir,'data',name)))
  const cfgFile=path.join(dir,'config/portable.json'),contents=fs.readFileSync(cfgFile,'utf8')
  assert(!contents.includes(pass)&&!contents.includes('ADMIN_PASSWORD'))
  assert.equal(JSON.parse(contents).SYNCSERVER_BASE_PATH,'')
  const auth1=await login(api1,pass),g1=await grants(api1,auth1);assert(!g1.sourceEnabled);const fp=g1.fingerprint
  for (const route of ['/admin/portable/open','/admin/portable/verify','/settings']) {
    await post(api1+route,{},{...auth1,origin:url1,'x-pictelier-panel':'1'},404)
  }
  await panel('verify',{password:random()},403);assert((await panel('verify',{password:pass})).ok)
  assert.equal((await get(api1+'/runtime-preferences',auth1)).persistInputOnRestart,true)
  await request(api1+'/admin/distribution',{method:'PUT',headers:{...auth1,'content-type':'application/json'},body:JSON.stringify({enabled:true})})
  const {code}=await (await post(api1+'/admin/usage-codes',{name:'网页端验收'},auth1)).json()
  const loginWeb=await post(api1+'/auth/code/login',{code})
  assert.equal((await loginWeb.json()).role,'user')
  const visitor={cookie:loginWeb.headers.get('set-cookie').split(';')[0]}
  assert.equal((await get(api1+'/auth/status',visitor)).role,'user')
  await grants(api1,visitor,403);await login(api1,code,401)
  assert.equal((await get(api1+'/auth/status',auth1)).role,'admin')
  console.log('PASS default web 8787 configuration; isolated loopback Web usage-code session and separate administrator permissions')
  await checkExitDuringUpload(a,panel,api1,auth1,img)
  assert.match(fp,/^[0-9a-f]{8}…[0-9a-f]{8}$/);verifyIdentity(dir,fp)
  console.log('PASS initial configuration, 29 fields (27 public, 2 credentials), private control only, single instance, admin login, independent KDF check')
  panel=await a.panel();view=await read(panel)
  assert(!view.first&&view.running&&!JSON.stringify(view).includes(secret)&&!JSON.stringify(view).includes('PASSWORD_RECORD'))
  await save(panel,view,{},random(),{},403);await save(panel,view,{APP_SECRET:random()},pass,{},400)
  await save(panel,view,{APP_DATA_DIR:'.\\elsewhere'},pass,{},400)
  const busy=await lockedPort()
  try{await save(panel,view,{APP_PORT:busy.address().port},pass,{rotateIdentity:true},409)}finally{busy.close()}
  assert(fs.readFileSync(cfgFile,'utf8')===contents);assert.equal((await grants(api1,auth1)).fingerprint,fp)
  await save(panel,view,{WEB_ENABLED:false},pass)
  const claim=net.createServer().listen(p1,local);await once(claim,'listening')
  try{
    const ch=a.channel();assert(ch[0]?.startsWith('pictelier-')&&ch[1]?.length===64)
    await pipeRequest([ch[0],random()],'/api/auth/status',{},403)
    await pipeRequest(ch,'/',{},404)
    assert.equal((await pipeRequest(ch,'/api/auth/status',auth1)).role,'admin')
    await pipeRequest(ch,'/api/admin/data/media-stats',auth1)
    view=await read(panel);assert(!view.config.WEB_ENABLED)
    await save(panel,view,{WEB_ENABLED:true},pass,{},409)
    assert(!(await read(panel)).config.WEB_ENABLED)
    assert.equal((await pipeRequest(a.channel(),'/api/auth/status',auth1)).role,'admin')
  }finally{await new Promise(done=>claim.close(done))}
  await save(panel,view,{WEB_ENABLED:true},pass);view=await read(panel)
  assert.equal((await grants(api1,auth1)).fingerprint,fp);await homeCheck(url1+'/','/assets/')
  assert.equal((await get(api1+'/auth/status',visitor)).role,'user')
  console.log('PASS web off: TCP port released, authenticated pipe only, no homepage, data management; conflict rollback and web on')
  const p2=await freePort(),url2=origin(p2),api2=url2+'/a/api'
  const advanced={APP_PORT:p2,APP_BASE_PATH:'web',ASSETS_BASE_PATH:'/s/',API_BASE_PATH:'a',MEDIA_BASE_PATH:'m',REFERENCE_BASE_PATH:'r',HEALTH_BASE_PATH:'h',SYNCSERVER_BASE_PATH:'sync',
    TRUSTED_PROXIES:'192.0.2.4/32',CORS_ORIGIN:url2,ADMIN_PASSWORD:changed,ALLOW_SYNC_SOURCE:'yes',UPLOAD_MAX_FILE_MB:1,UPLOAD_MAX_TOTAL_MB:2,
    MEM_LIMIT_MB:1600,PIDS_LIMIT:64,HEALTH_INTERVAL_SEC:5,HEALTH_RETRIES:2,HEALTH_TIMEOUT_SEC:3,HEALTH_START_PERIOD_SEC:0,
    AUTO_OPEN:false,RESTART_ON_FAILURE:false,LOG_MAX_FILES:2,LOG_MAX_MB:2}
  assert.equal((await save(panel,view,advanced,pass)).appUrl,url2+'/web/');assert(a.limits.includes('1600/64'))
  assert.equal(JSON.parse(fs.readFileSync(cfgFile,'utf8')).SYNCSERVER_BASE_PATH,'sync')
  await homeCheck(url2+'/web/','/s/assets/');assert((await get(url2+'/h/health')).ok)
  await get(url2+'/r/references/.check/test',{},404).then(v=>assert.match(v.message,/检测图片/))
  await login(api2,pass,401);await grants(api2,auth1,401)
  let auth=await login(api2,changed),g2=await grants(api2,auth);assert.equal(g2.fingerprint,fp);assert(g2.sourceEnabled)
  const form=new FormData();form.append('images',new Blob([Buffer.alloc(1200000)],{type:'image/png'}),'fixture.png')
  await request(api2+'/tasks',{method:'POST',headers:auth,body:form},413)
  await a.exit();insertWork(dir,img)
  const relocated=path.join(work,'同机 移动');assert(path.dirname(dir)===work&&!fs.existsSync(relocated));fs.renameSync(dir,relocated);dir=relocated
  a=launch(dir,'boot-tray');assert.equal((await a.next('state','running'))[2],url2+'/web/');await imageCheck(url2,auth,img)
  assert.equal((await grants(api2,auth)).fingerprint,fp)
  await syncStatus(url2+'/web/','/sync/syncserver',true)
  console.log('PASS seven prefixes, session invalidation, upload limits, port conflict, password change, restart, folder move and authenticated PNG')
  const second=copy('绘坊 B'), b=launch(second),bp=await b.panel(''),bv=await read(bp),p3=await freePort(),api3=origin(p3)+'/api'
  const bfields={...first,APP_PORT:p3,INSTANCE_NAME:'验收实例 B',APP_DATA_DIR:path.join(work,'独立 数据')}
  await save(bp,bv,{...bfields,APP_DATA_DIR:path.join(dir,'data')},'',{},409)
  await save(bp,bv,bfields);const ba=await login(api3,pass),bf=(await grants(api3,ba)).fingerprint;assert.notEqual(bf,fp)
  const together={cookie:auth.cookie+'; '+ba.cookie}
  assert.equal((await grants(api2,together)).fingerprint,fp);assert.equal((await grants(api3,together)).fingerprint,bf)
  const recv=api3+'/admin/instance-sync/',send=api2+'/admin/instance-sync/'
  const plain={slot:1,enabled:false,address:url2+'/web/'}
  await checkSource(recv,plain.address,ba,true)
  await checkSource(send,origin(p3)+'/',auth,false)
  await post(recv+'start',plain,ba,400)
  const clock=delta=>new Date(Date.now()+(480+delta)*60000).toISOString().slice(11,16)
  const schedule={window:{start:clock(120),end:clock(180)}}
  const issue=await (await post(send+'issue',{schedule},auth)).json()
  const [slot]=await (await post(recv+'slots',{...plain,code:issue.code},ba)).json()
  assert(slot.paired&&!slot.enabled);assert.equal(slot.fingerprint,fp)
  const [grant]=(await grants(api2,auth)).grants
  assert.equal(grant.fingerprint,bf);assert.equal(grant.lastUsedAt,null)
  console.log('PASS separate same-secret identities, data lock, external data directory and actual two-way signed pairing')
  const hourly={...plain,enabled:true,interval:{unit:'hours',minutes:75}}
  const change={...hourly,planRevision:slot.planRevision}
  for(const bad of [{includeUsers:true},{address:url1},{schedule},{code:issue.code},{interval:{unit:'hours',minutes:14}}])await post(recv+'slots',{...change,...bad},ba,400)
  const [updated]=await (await post(recv+'slots',change,ba)).json()
  assert(updated.paired&&!updated.includeUsers&&updated.nextAt>Date.now());assert.deepEqual(updated.interval,hourly.interval)
  assert.deepEqual(updated.schedule,schedule);assert.equal(updated.fingerprint,fp)
  await post(recv+'slots',change,ba,400)
  assert.deepEqual((await grants(api2,auth)).grants,[grant])
  await post(send+'source-pause',{paused:true},auth)
  await post(recv+'start',hourly,ba,409)
  assert(!(await get(recv+'slots',ba))[0].cooldownUntil)
  await post(send+'source-pause',{paused:false},auth)
  const started=Date.now()
  const result=await (await post(recv+'start',hourly,ba)).json()
  assert(result.confirmed && result.importedTasks===1 && result.importedImages===1,'expected one immediate out-of-window transfer')
  const [after]=await get(recv+'slots',ba)
  assert(after.cooldownUntil>=started+900000 && after.cooldownUntil<=Date.now()+900000)
  assert(!after.reservation);assert.equal(after.nextAt,updated.nextAt)
  const again=await post(recv+'start',hourly,ba,429)
  assert(+again.headers.get('retry-after')>0)
  const [off]=await (await post(recv+'slots',{...plain,planRevision:after.planRevision},ba)).json()
  assert.equal(off.nextAt,null);assert.equal(off.cooldownUntil,after.cooldownUntil)
  await post(recv+'start',plain,ba,429)
  const [daily]=await (await post(recv+'slots',{...plain,enabled:true,interval:{unit:'days',days:2},planRevision:off.planRevision},ba)).json()
  assert.equal(daily.cooldownUntil,after.cooldownUntil);assert.equal(daily.fingerprint,fp)
  await b.exit()
  const restarted=launch(second);await restarted.next('state','running')
  const [persisted]=await get(recv+'slots',ba)
  assert.deepEqual(persisted,daily);assert.equal((await grants(api2,auth)).grants[0].id,grant.id)
  await post(recv+'start',{...plain,enabled:true,interval:daily.interval},ba,429)
  await restarted.exit()
  console.log('PASS paired-only manual transfer outside scheduled hours, no re-pair on schedule changes, pause and cooldown after restart')
  panel=await a.panel();view=await read(panel)
  await save(panel,view,{APP_DATA_DIR:bfields.APP_DATA_DIR,APP_SECRET:random()},changed,{confirmDataChange:true,rotateIdentity:true},409)
  assert.equal((await grants(api2,auth)).grants[0].fingerprint,bf);await imageCheck(url2,auth,img)
  await a.exit();a=launch(dir,'configure');panel=await a.panel('');view=await read(panel);assert(!view.running)
  await save(panel,view,{APP_SECRET:random()},changed,{rotateIdentity:true},409);assert(!(await read(panel)).running)
  await save(panel,view,{},changed,{rotateIdentity:true});await grants(api2,auth,401);auth=await login(api2,changed)
  const rotated=await grants(api2,auth);assert.notEqual(rotated.fingerprint,fp);assert.equal(rotated.grants.length,0)
  await imageCheck(url2,auth,img);await a.exit()
  console.log('PASS wrong database secret rollback, settings-only mode and explicit identity rotation retaining media')
  // Seal synthetic bytes with different DPAPI entropy. This mimics an unreadable machine envelope, not another physical host.
  const script="Add-Type -AssemblyName System.Security; $data=[byte[]]::new(48); [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($data); [Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect($data, [byte[]](17,33,45), [Security.Cryptography.DataProtectionScope]::LocalMachine))"
  const fixture=spawnSync(path.join(process.env.SystemRoot,'System32/WindowsPowerShell/v1.0/powershell.exe'),['-NoProfile','-NonInteractive','-Command',script],{windowsHide:true,timeout:15000,encoding:'utf8'})
  assert.equal(fixture.status,0);const box=fixture.stdout.trim();assert(box.length>80)
  useDB(dir,db=>db.prepare("UPDATE app_settings SET value_json=? WHERE key='instance_sync_identity'").run(JSON.stringify('win4:'+sha(box)+':'+box)))
  a=launch(dir);const state=await a.next('state','running');assert.match(state[3],/重新配对/)
  await grants(api2,auth,401);auth=await login(api2,changed);const rebound=(await grants(api2,auth)).fingerprint
  assert.notEqual(rebound,rotated.fingerprint);verifyIdentity(dir,rebound);await imageCheck(url2,auth,img);await a.exit()
  a=launch(dir);await a.next('state','running');assert.equal((await grants(api2,auth)).fingerprint,rebound);await a.exit()
  const log=fs.readFileSync(path.join(dir,'logs/service.log'),'utf8');for (const s of [pass,changed,secret])assert(!log.includes(s))
  assert(!fs.readdirSync(path.join(dir,'config')).some(f=>f.endsWith('.tmp')))
  console.log('PASS simulated machine mismatch, stable reboot, protected data preserved, logs and clean shutdown')
  // Reinstall from a cold data-only copy. Neither the former config nor OS profile is used to recover APP_SECRET.
  for (const [mode,credential] of [['password',changed],['code',firstCode]]) {
    const fresh=copy(`重装恢复-${mode}`), dest=path.join(fresh,'data'), db=path.join(dest,'app.db'), vault=path.join(dest,'Pictelier.recovery')
    fs.cpSync(path.join(dir,'data'),dest,{recursive:true,errorOnExist:true,force:false})
    const dbHash=sha(fs.readFileSync(db)),vaultHash=sha(fs.readFileSync(vault)), port=await freePort()
    assert(port!==8787 && !fs.existsSync(path.join(fresh,'config')))
    const instance=launch(fresh), localPanel=await instance.panel(''), blank=await read(localPanel)
    const settings={HOST:local,APP_PORT:port,MEDIA_BASE_PATH:'m',ADMIN_PASSWORD:random()}
    await save(localPanel,blank,settings,'',{dataMode:mode,dataCredential:random()},403)
    assert(!fs.existsSync(path.join(fresh,'config','portable.json')) && sha(fs.readFileSync(db))===dbHash && sha(fs.readFileSync(vault))===vaultHash,'wrong credential touched existing data')
    await save(localPanel,blank,settings,'',{dataMode:mode,dataCredential:credential,protect:true})
    const signed=await login(origin(port)+'/api',settings.ADMIN_PASSWORD)
    await imageCheck(origin(port),signed,img)
    assert(!fs.readFileSync(path.join(fresh,'config','portable.json'),'utf8').includes(secret))
    await instance.exit()
    console.log('PASS clean reinstall with only original data folder via '+mode+': existing artwork verified, wrong credential left database unchanged')
  }
  // Simulate the exact R1 public fields and plaintext data secret, with no recovery metadata.
  const legacy=copy('R1 升级'), legacyFile=path.join(legacy,'config','portable.json')
  const old=JSON.parse(contents);delete old.RECOVERY;delete old.PASSWORD_BACKUP;delete old.SYNCSERVER_BASE_PATH
  old.APP_BASE_PATH='web';old.API_BASE_PATH='a'
  old.APP_PORT=await freePort();assert(old.HOST===local && old.APP_PORT!==8787)
  fs.mkdirSync(path.dirname(legacyFile));fs.writeFileSync(legacyFile,JSON.stringify(old),{flag:'wx'})
  const migrated=launch(legacy,'boot-tray');await migrated.next('state','running')
  const panelR1=await migrated.panel(),r1=await read(panelR1)
  assert(!r1.first&&!r1.hasRecovery&&!r1.protectedSecret)
  assert.equal(r1.config.SYNCSERVER_BASE_PATH,'')
  assert(fs.readFileSync(legacyFile,'utf8')===JSON.stringify(old),'loading an old profile must not rewrite it')
  const legacyHome=origin(old.APP_PORT)+'/web/',legacyApi=origin(old.APP_PORT)+'/a/api'
  await syncStatus(legacyHome,'/syncserver',false)
  const legacyAuth=await login(legacyApi,pass),legacyFingerprint=(await grants(legacyApi,legacyAuth)).fingerprint
  await panelR1('secure',{revision:r1.revision,protect:true,newCode:random(),currentPassword:pass})
  const secured=await read(panelR1),saved=fs.readFileSync(legacyFile,'utf8')
  assert(secured.hasRecovery&&fs.existsSync(path.join(legacy,'data','Pictelier.recovery'))&&!saved.includes(secret))
  assert.equal(JSON.parse(saved).SYNCSERVER_BASE_PATH,'')
  await save(panelR1,secured,{SYNCSERVER_BASE_PATH:'sync'},pass)
  await syncStatus(legacyHome,'/sync/syncserver',false)
  assert(JSON.parse(fs.readFileSync(legacyFile,'utf8')).PASSWORD_RECORD===old.PASSWORD_RECORD)
  assert.equal((await grants(legacyApi,legacyAuth)).fingerprint,legacyFingerprint)
  await migrated.exit();console.log('PASS existing R1 profile: independent sync path, recovery and Windows user protection, credentials and fingerprint retained')
  await exerciseRecovery({copy,launch,read,save,login,grants,get,post,freePort,origin,random,local})
}
try{await main()}finally{
  await Promise.all([...live].map(async p=>{const end=once(p,'close');p.kill();await end}))
  // On Windows the running test process can still hold Sharp/SQLite DLLs. Clean up from the parent after exit.
  console.log('QA directory:',work)
}
