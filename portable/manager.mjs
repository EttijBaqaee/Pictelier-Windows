import fs from 'node:fs'
import net from 'node:net'
import http from 'node:http'
import path from 'node:path'
import { fork } from 'node:child_process'
import { createRequire } from 'node:module'
import { createHmac, randomBytes, randomUUID } from 'node:crypto'
import { createInterface } from 'node:readline'
import { matchesPassword } from '../server/dist/lib/portable.js'
import { secureConfig, restoreDirectory } from './config.mjs'
import { backupSecret, openCode, openPassword, restoreSecret } from './recovery.mjs'
import { assemble, base, configDir, core, dataPath, defaults, fail, home, load, message, prefix, prepareDirectory, publicFields, root, stage } from './config.mjs'

const Database = createRequire(path.join(core,'server','package.json'))('better-sqlite3')
const logDir = path.join(root, 'logs')
const input = createInterface({input:process.stdin,crlfDelay:Infinity})
const output = (...fields) => process.stdout.write(fields.map(f => String(f??'').replace(/[\r\n\t]/g,' ')).join('\t')+'\n')
let cfg = null, revision = randomUUID(), running = null, fault = '', transition = false, closing = false
let limitResult, retry, failures = [], invalidAttempts = [], controlLock
const notify = text => output('notice',text)
const locked = () => !!cfg && !cfg.APP_SECRET
const status = (state,info='') => output('state',state,cfg?.INSTANCE_NAME||defaults.INSTANCE_NAME,running?.ready?home(running.cfg):'',info)
function display() {
  // Non-login cache scope: stable across sign-ins, scoped to this data location and data key.
  if (cfg) output('config',JSON.stringify(publicFields(cfg)),running?.pipe,running?.token,
    locked()?'':createHmac('sha256',cfg.APP_SECRET).update('Pictelier/desktop/cache/v2:'+cfg.APP_DATA_DIR.toLowerCase()).digest('hex'))
  if (running?.ready) status(running.weak ? 'warning':'running',running.weak?'健康检查暂时没有响应，服务未被强制停止。':running.changed?'同步指纹已更新，需重新配对。历史作品已保留。':'')
  else if (locked()) status('stopped','请用原管理员密码或恢复码解锁应用密钥。')
  else if (cfg && !fault) status('stopped','仅配置模式：尚未启动绘坊，保存后生效。')
  else status(cfg?'error':'first',fault)
}
function log(event) {
  try {
    const settings = cfg || defaults
    const dest = i => path.join(logDir, i ? `service.${i}.log` : 'service.log')
    if ((fs.statSync(dest(0),{throwIfNoEntry:false})?.size || 0) >= settings.LOG_MAX_MB * 1048576) {
      for (let i = 29; i >= 0; --i) if (fs.existsSync(dest(i))) {
        if (i+1 >= settings.LOG_MAX_FILES) fs.unlinkSync(dest(i))
        else fs.renameSync(dest(i),dest(i+1))
      }
    }
    fs.appendFileSync(dest(0), `${new Date().toISOString()} ${event}\r\n`)
  } catch { /* An unavailable log must not stop the application. */ }
}
function lock(dir, name) {
  let db
  try {
    db = new Database(path.join(dir,name),{timeout:100})
    db.exec('BEGIN EXCLUSIVE')
    return db
  } catch {
    db?.close()
    fail('目录不可写或已被另一实例占用。请关闭原实例，或选用另一个专用数据目录。',409)
  }
}
function limits(c) {
  return new Promise((resolve,reject) => {
    const timer = setTimeout(() => limitResult?.(false),8000)
    limitResult = ok => {
      clearTimeout(timer); limitResult = null
      if (ok) resolve()
      else reject(Object.assign(Error('无法应用进程或内存上限，请检查 Windows 作业限制。'),{safe:true}))
    }
    output('limits',c.MEM_LIMIT_MB,c.PIDS_LIMIT)
  })
}
async function portCheck(c) {
  if (!c.WEB_ENABLED) return
  await new Promise((resolve,reject) => {
    const socket = net.createServer()
    socket.once('error',()=>reject(Object.assign(Error(`APP_PORT ${c.APP_PORT} 已占用或不允许监听，请换一个端口。`),{safe:true,status:409})))
    socket.listen({host:c.HOST,port:c.APP_PORT,exclusive:true,ipv6Only:false},()=>socket.close(resolve))
  })
}
const busyText = '仍有排队、处理、上传、下载或维护任务。请先暂停接单，待任务结束后重试。'
async function stop() {
  const child = running
  if (!child) return
  if (!child.ready) fail('服务正在启动，请稍后再试。',409)
  child.stopping = true
  const result = await new Promise(resolve => {
    const timer = setTimeout(()=>done('timeout'),10000)
    function done(code) {clearTimeout(timer);child.stopResult=null;resolve(code)}
    child.stopResult = done
    if (!child.proc.connected) done('timeout')
    else child.proc.send('stop',e=>{if(e)done('timeout')})
  })
  if (result !== 'stopped') {
    child.stopping=false
    if (result?.type==='busy') throw Object.assign(Error(busyText),{safe:true,status:409,activity:result.activity||{}})
    fail('服务未确认停止。未覆盖原配置，请稍后重试。',409)
  }
}
function monitor(child) {
  const c = child.cfg
  const grace = Date.now()+1000*c.HEALTH_START_PERIOD_SEC
  const url = base(c)+[prefix(c.HEALTH_BASE_PATH),'health'].filter(Boolean).join('/')
  let missed=0, pending=false
  child.health=setInterval(async()=>{
    if (pending || transition || Date.now()<grace) return
    pending=true
    let ok=false
    try {
      const signal=AbortSignal.timeout(1000*c.HEALTH_TIMEOUT_SEC)
      if(child.pipe) {
        ok=await new Promise((resolve,reject)=>{
          http.get({socketPath:'\\\\.\\pipe\\'+child.pipe,path:new URL(url).pathname,headers:{'x-pictelier-desktop':child.token},signal,agent:false},res=>{
            res.resume();res.on('error',reject);res.on('end',()=>resolve(res.statusCode===200))
          }).on('error',reject)
        })
      }else{
        const res=await fetch(url,{redirect:'error',signal})
        ok=res.ok && (await res.json()).ok===true
      }
    } catch {} finally {pending=false}
    if (child!==running || transition) return
    missed=ok?0:missed+1
    const weak=missed>=c.HEALTH_RETRIES
    if (weak!==child.weak) {child.weak=weak; log(weak?'health-warning':'health-restored');display()}
  },1000*c.HEALTH_INTERVAL_SEC)
}
function afterCrash() {
  fault='服务异常退出，请核对配置和日志。'
  failures = failures.filter(t=>Date.now()-t<60000)
  if (cfg?.RESTART_ON_FAILURE && failures.length<3) {
    failures.push(Date.now());status('starting','服务异常退出，正在重试…')
    retry=setTimeout(()=>{if (!running && !transition && !closing) void startSaved(false)},2000*failures.length)
  } else display()
}
async function start(c,rotate=false,pending=null) {
  await portCheck(c)
  const data = prepareDirectory(c)
  await limits(c)
  const lease = lock(data,'.pictelier-lock')
  const pipe=c.WEB_ENABLED?'':'pictelier-'+randomBytes(16).toString('hex')
  const token=pipe?randomBytes(32).toString('hex'):''
  const env = { ...process.env, NODE_ENV:'production', HOST:c.HOST, PORT:String(c.APP_PORT), DATA_DIR:data,
    PICTELIER_DESKTOP_PIPE:pipe, PICTELIER_DESKTOP_TOKEN:token,
    WEB_DIST_DIR:path.join(core,'dist'), FFMPEG_PATH:path.join(core,'ffmpeg.exe'),
    ADMIN_PASSWORD:c.PASSWORD_RECORD, APP_SECRET:c.APP_SECRET, PICTELIER_PORTABLE:'1',
    PICTELIER_NEW_INSTANCE:rotate?'1':'0' }
  for (const name of Object.keys(defaults)) if (name.endsWith('_BASE_PATH') || ['TRUSTED_PROXIES','CORS_ORIGIN','ALLOW_SYNC_SOURCE','UPLOAD_MAX_FILE_MB','UPLOAD_MAX_TOTAL_MB'].includes(name)) env[name]=String(c[name])
  for (const name of ['NODE_OPTIONS','NODE_PATH','PICTELIER_DATA_PREFLIGHT_FAILED','ACCESS_LOG_VERBOSE','ACCESS_LOG_MEDIA_ONLY']) delete env[name]
  if (pipe) {env.TRUSTED_PROXIES='';env.ALLOW_SYNC_SOURCE='no';env.HOST='127.0.0.1'}
  let proc
  try {
    proc = fork(path.join(core,'server','dist','index.js'),[],{cwd:core,env,silent:true,windowsHide:true,execArgv:[]})
  } catch(e) {lease.close();throw e}
  const child = running = {proc,cfg:c,pipe,token,ready:false,stopping:false,changed:false,weak:false}
  let reason='启动失败。请检查运行库、数据目录、端口或资源限制。'
  log('starting')
  // Persist only structured event codes, never user requests, paths or credentials.
  for (const stream of [proc.stdout,proc.stderr]) createInterface({input:stream}).on('line',line=>{
    if (line.includes('EADDRINUSE')) reason='APP_PORT 已被占用，请选择其他端口。'
    if (line.includes('ERR_DLOPEN_FAILED')) reason='Windows 原生模块加载失败，请检查平台和依赖文件。'
    const code = line.match(/\b(?:ERR_[A-Z_]+|SQLITE_[A-Z_]+|EADDRINUSE|EPERM|EACCES|ENOMEM|ENOSPC|ENOENT)\b/)?.[0]
    if(code) log('service '+code)
  })
  return new Promise((resolve,reject)=>{
    const timer = setTimeout(()=>{reason='启动检查超时，请检查数据库和磁盘。';child.stopping=true;proc.kill()},48000)
    proc.on('message',m=>{
      if (running!==child) return
      if (m?.type==='startup-error') reason=m.message
      if (m?.type==='busy') child.stopResult?.(m)
      if (m?.type==='device-changed') child.changed=true
      if (m?.type==='prepared' && !child.stopping && !child.ready) {
        try {pending?.commit();proc.send('activate')}
        catch {reason='配置写入失败，请检查目录权限和剩余空间。';child.stopping=true;proc.kill()}
      }
      if (m?.type==='ready' && !child.stopping && !child.ready) {
        clearTimeout(timer);child.ready=true;monitor(child);log('ready');resolve()
      }
    })
    proc.on('error',()=>{log('service-process-error')})
    proc.once('close',code=>{
      clearInterval(child.health);clearTimeout(timer);lease.close();log(`stopped ${code}`)
      if (running===child) running=null
      child.stopResult?.('stopped')
      if (!child.ready) reject(Object.assign(Error(reason),{safe:true,status:409}))
      else if (!child.stopping && !transition && !closing) afterCrash()
    })
  })
}

async function startSaved(auto) {
  transition=true;status('starting')
  try {await start(cfg);fault='';if(auto && cfg.AUTO_OPEN)output('show')}
  catch(e){fault=message(e);log('startup-failed')}
  finally {transition=false;display()}
}
function verify(password) {
    if (!cfg) fail('尚未配置管理员。',403)
    invalidAttempts=invalidAttempts.filter(t=>Date.now()-t<60000)
    if (invalidAttempts.length>=6) fail('当前管理员密码验证过于频繁，请稍后重试。',429)
    if (typeof password!=='string' || !matchesPassword(password,cfg.PASSWORD_RECORD)) {invalidAttempts.push(Date.now());fail('当前管理员密码不正确。',403)}
    invalidAttempts=[]
    return {ok:true}
}
function checkRequest(body){
  if (transition || closing) fail('服务正在切换，请稍后再试。',409)
  if (!body || body.revision!==revision) fail('当前设置已更新，请刷新后重试。',409)
}
async function save(body){
  checkRequest(body)
  if(locked())fail('请先通过原管理员密码或恢复码解锁。',403)
  if(cfg)verify(body.currentPassword)
  const values={...body.config}
  if(!cfg){
    if(!body.newCode)fail('请单独保存首次配置的恢复码。')
    if(body.backup)values.APP_SECRET=restoreSecret(body.backup,body.passphrase)
    else if(body.dataMode)values.APP_SECRET=restoreDirectory(values.APP_DATA_DIR,body.dataMode,body.dataCredential)
  }
  const next=assemble(values,cfg,body.confirmDataChange,!!running?.ready)
  secureConfig(next,cfg,values.ADMIN_PASSWORD||body.currentPassword,cfg?'':body.newCode,cfg?!!cfg.APP_SECRET_DPAPI:body.protect===true)
  return applyConfig(next,body.rotateIdentity===true)
}
function manageCredentials(op,body){
  checkRequest(body)
  if(!cfg)fail('请先完成首次设置。',409)
  if(op==='resetAdmin'){
    invalidAttempts=invalidAttempts.filter(t=>Date.now()-t<60000)
    if(invalidAttempts.length>=6)fail('验证过于频繁，请稍后重试。',429)
    let secret
    try{secret=openCode(cfg.RECOVERY,body.code)}catch(e){invalidAttempts.push(Date.now());throw e}
    if(cfg.APP_SECRET && cfg.APP_SECRET!==secret)fail('恢复信息与当前应用密钥不一致。',403)
    const normalized=s=>String(s).replace(/[\s-]/gu,'').toLowerCase()
    if(!body.password||!body.newCode||normalized(body.newCode)===normalized(body.code))fail('请输入新密码并保存新的恢复码。')
    const next=assemble({...publicFields(cfg),APP_SECRET:secret,ADMIN_PASSWORD:body.password},cfg,false,!!running?.ready)
    secureConfig(next,cfg,body.password,body.newCode,!!cfg.APP_SECRET_DPAPI)
    invalidAttempts=[]
    return applyConfig(next,false)
  }
  verify(body.currentPassword)
  if(op==='unlock'){
    if(!locked())fail('本实例无需解锁。',409)
    const secret=openPassword(cfg.PASSWORD_BACKUP,body.currentPassword)
    const unlocked={...cfg,APP_SECRET:secret}
    return applyConfig(secureConfig({...unlocked},unlocked,body.currentPassword,'',true),false)
  }
  if(locked()||!running?.ready)fail('请先登录运行中的本机实例。',403)
  if(op==='exportRecovery'){
    if(body.passphrase===body.currentPassword)fail('恢复口令不能与管理员密码相同。')
    const backup=backupSecret(cfg.APP_SECRET,body.passphrase)
    if(restoreSecret(backup,body.passphrase)!==cfg.APP_SECRET)fail('恢复文件验证失败。')
    return {backup}
  }
  if(typeof body.protect!=='boolean'||(!cfg.RECOVERY&&!body.newCode))fail('请先生成并单独保存恢复码。')
  const next=secureConfig({...cfg},cfg,body.currentPassword,body.newCode,body.protect)
  prepareDirectory(next)
  const pending=stage(next)
  try{pending.commit()}catch(e){pending.discard();throw e}
  cfg=running.cfg=next;revision=randomUUID();log('credential-protection-updated')
  return {ok:true}
}
async function applyConfig(next,rotate) {
  const wasRunning=!!running?.ready
  transition=true;clearTimeout(retry);status('saving')
  let pending, stopped=false
  try {
    if (!running?.cfg.WEB_ENABLED || next.APP_PORT!==running?.cfg.APP_PORT) await portCheck(next)
    prepareDirectory(next)
    pending=stage(next)
    await stop();stopped=true
    await start(next,rotate,pending)
    cfg=next;revision=randomUUID();failures=[];fault='';log('configuration-applied')
    return {ok:true,appUrl:home(cfg)}
  } catch(e) {
    pending?.discard()
    if (stopped && running?.ready) await stop()
    if (wasRunning && stopped && cfg && !running) {
      try { await start(cfg);fault='' }
      catch(other){fault='原配置未覆盖，恢复启动失败：'+message(other);fail(fault,409)}
    }
    throw e
  } finally {transition=false;display()}
}

// Only a manual exit gets a cancellable waiting dialog. Updates still abort
// their handoff on a busy response, and configuration changes still get 409.
async function shutdown(requestId) {
  closing=true;clearTimeout(retry)
  try {
    await stop()
    controlLock?.close()
    if (requestId) output('answer',requestId,200,JSON.stringify({stopping:true}))
    process.stdout.end('bye\n',()=>process.exit(0))
  } catch(e) {
    closing=false
    if (requestId && e.activity) output('answer',requestId,200,JSON.stringify({busy:true,...e.activity}))
    else if (requestId) throw e
    else notify(message(e))
  }
}

// This is a private parent/child RPC over redirected stdio, never an HTTP service.
async function control(line) {
  const [,id,op,json,extra]=line.split('\t')
  if (!/^[0-9a-f]{32}$/.test(id)) return
  try {
    if (!controlLock || transition || closing) fail('服务正在切换，请稍后再试。',409)
    if (extra!==undefined || !json || json.length>131072) fail('配置格式无效。')
    const body=JSON.parse(json)
    if (op==='exitIfIdle') return await shutdown(id)
    let result
    if(op==='read') result={first:!cfg,config:publicFields(cfg||defaults),revision,running:!!running?.ready,appUrl:running?.ready?home(running.cfg):'',error:fault,
      hasRecovery:!!cfg?.RECOVERY,protectedSecret:!!cfg?.APP_SECRET_DPAPI,locked:locked()}
    else if(op==='save') result=await save(body)
    else if(['resetAdmin','secure','exportRecovery','unlock'].includes(op)) result=await manageCredentials(op,body)
    else if(op==='verify') result=verify(body.password)
    else fail('无效的操作。',400)
    output('answer',id,200,JSON.stringify(result))
  } catch(e) {output('answer',id,e.status||500,JSON.stringify({message:message(e)}))}
}
async function boot(configure,tray) {
  fs.mkdirSync(configDir,{recursive:true});fs.mkdirSync(logDir,{recursive:true})
  controlLock=lock(configDir,'.launcher-lock')
  cfg=load()
  if(locked()){display();output('setup')}
  else if(cfg && !configure) await startSaved(!tray)
  else {display();if(!tray)output('setup')}
}
let initialized=false
input.on('line',async command=>{
  if(command==='limit-ok'||command==='limit-error'){limitResult?.(command==='limit-ok');return}
  if(['boot','configure','boot-tray'].includes(command)&&!initialized){initialized=true;try{await boot(command==='configure',command==='boot-tray')}catch(e){output('fatal',message(e));process.exitCode=1;input.close()}return}
  if(!initialized || closing) return
  if (command.startsWith('rpc\t')) {await control(command);return}
  if (transition) {notify('操作正在进行，请稍后重试。');return}
  if (command==='exit') await shutdown()
  else if (command==='settings') output('setup')
  else if (command==='data') {
    if (cfg&&fs.existsSync(dataPath(cfg))) output('folder',dataPath(cfg))
    else notify('数据目录尚未创建，请先保存设置。')
  }
})
input.on('close',()=>{if(!closing) process.exit(1)})
