// Called by verify.mjs. Only use disposable copies of a clean build and generated credentials.
import assert from 'node:assert/strict'
import { randomBytes } from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

export async function exerciseRecovery({copy,launch,read,save,login,grants,get,post,freePort,origin,random,local}) {
  assert(local==='127.0.0.1','recovery requires IPv4 loopback')
  const dir=copy('恢复验收'),file=path.join(dir,'config','portable.json')
  const port=await freePort(),base=origin(port),api=base+'/api'
  assert(port>0 && port!==8787 && base===`http://127.0.0.1:${port}`,'dedicated loopback port required')
  const original=random(),rotated=random(),replacement=random(),rebound=random()
  const secret=random(),password=random(),nextPassword=random(),finalPassword=random(),passphrase=random()
  const confidential=[password,nextPassword,finalPassword,secret,original,rotated,replacement,rebound,passphrase]
  const redacted=value=>!confidential.some(s=>value.includes(s))
  const snapshot=()=>fs.readFileSync(file,'utf8')
  function protectedConfig() {
    const text=snapshot(),config=JSON.parse(text)
    assert(redacted(text) && !Object.hasOwn(config,'APP_SECRET') && !Object.hasOwn(config,'ADMIN_PASSWORD'),'plain credential in protected config')
    assert(config.APP_SECRET_DPAPI && config.RECOVERY && config.PASSWORD_RECORD,'missing protected credentials')
    assert(redacted(fs.readFileSync(path.join(dir,'data','Pictelier.recovery'),'utf8')),'plain credential in recovery copy')
    return config
  }
  async function mustReject(op,label,status=403) {
    let refused=false
    try { await op() } catch (error) { refused=error?.safe===true && error.status===status && redacted(error.message) }
    assert(refused,label)
  }
  const tools=await import(pathToFileURL(path.join(dir,'core','portable','recovery.mjs')).href)
  const envelope=await tools.wrapCode(secret,original)
  assert(redacted(JSON.stringify(envelope)) && await tools.openCode(envelope,original)===secret,'recovery envelope round trip')
  assert(await tools.openCode(envelope,original.toUpperCase().match(/.{8}/g).join('-'))===secret,'formatted recovery code')
  await mustReject(()=>tools.openCode(envelope,random()),'wrong recovery code accepted')
  const passwordBox=await tools.wrapPassword(secret,password)
  assert(redacted(passwordBox) && await tools.openPassword(passwordBox,password)===secret,'password protection round trip')
  await mustReject(()=>tools.openPassword(passwordBox,random()),'wrong unlock password accepted')
  await mustReject(()=>tools.backupSecret(secret,'short'),'short file password accepted',400)
  const encrypted=await tools.backupSecret(secret,passphrase)
  assert(typeof encrypted==='string' && redacted(encrypted) && await tools.restoreSecret(encrypted,passphrase)===secret,'encrypted file round trip')
  await mustReject(()=>tools.restoreSecret(encrypted,random()),'wrong file password accepted')
  await mustReject(()=>tools.restoreSecret(encrypted.slice(0,Math.floor(encrypted.length/2)),passphrase),'damaged file accepted')
  const corrupt=JSON.parse(encrypted),bytes=Buffer.from(corrupt.data,'base64')
  bytes[0]^=1;corrupt.data=bytes.toString('base64')
  await mustReject(()=>tools.restoreSecret(JSON.stringify(corrupt),passphrase),'damaged payload accepted')
  const localBox=await tools.sealLocal(secret)
  assert(await tools.openLocal(localBox)===secret,'DPAPI round trip')

  let a=launch(dir),panel=await a.panel(''),view=await read(panel)
  assert(view.first && !fs.existsSync(file),'recovery copy is not empty')
  await save(panel,view,{HOST:local,APP_PORT:port,ADMIN_PASSWORD:password,APP_SECRET:secret},'',{newCode:original,protect:true})
  view=await read(panel)
  assert(view.running && view.hasRecovery && view.protectedSecret && !view.locked && redacted(JSON.stringify(view)),'unsafe recovery status')
  protectedConfig()
  const admin=await login(api,password),second=await login(api,password),fingerprint=(await grants(api,admin)).fingerprint
  assert(fingerprint && (await get(api+'/auth/status',second)).role==='admin','missing independent admin sessions')
  for(const op of ['secure','exportRecovery','resetAdmin']) {
    const response=await post(api+'/admin/portable/'+op,{},{...admin,origin:base},404)
    await response.arrayBuffer()
  }
  await save(panel,view,{INSTANCE_NAME:'恢复验收 · 保留配置'},password)
  view=await read(panel)
  assert(view.protectedSecret && view.hasRecovery && await tools.openCode(protectedConfig().RECOVERY,original)===secret,'ordinary save lost credentials')
  const unchanged=snapshot(),revision=view.revision
  await panel('secure',{revision,currentPassword:random(),protect:false,newCode:''},403)
  await panel('exportRecovery',{revision,currentPassword:random(),passphrase},403)
  const {backup}=await panel('exportRecovery',{revision,currentPassword:password,passphrase})
  assert(typeof backup==='string' && redacted(backup) && await tools.restoreSecret(backup,passphrase)===secret,'unusable export')
  assert(unchanged===snapshot() && (await read(panel)).revision===revision,'export or failed check mutated settings')
  const limitsBefore=a.limits.length
  assert((await panel('secure',{revision,currentPassword:password,protect:true,newCode:rotated})).ok,'rotate recovery code')
  view=await read(panel)
  assert(view.revision!==revision && a.limits.length===limitsBefore && (await grants(api,admin)).fingerprint===fingerprint,'rotation restarted or changed instance')
  await panel('secure',{revision,currentPassword:password,protect:false,newCode:''},409)
  const reset=(code,newPassword,newCode,expected=200)=>panel('resetAdmin',{revision:view.revision,code,password:newPassword,newCode},expected)
  const beforeReset=snapshot()
  await reset(original,nextPassword,replacement,403)
  assert(beforeReset===snapshot() && (await grants(api,admin)).fingerprint===fingerprint,'retired code changed instance')
  assert((await reset(rotated,nextPassword,replacement)).ok,'password recovery failed')
  view=await read(panel)
  await reset(rotated,finalPassword,rebound,403)
  await grants(api,admin,401);await grants(api,second,401);await login(api,password,401)
  const updated=await login(api,nextPassword)
  assert((await grants(api,updated)).fingerprint===fingerprint && view.config.INSTANCE_NAME==='恢复验收 · 保留配置','recovery changed identity or settings')
  assert(await tools.openCode(protectedConfig().RECOVERY,replacement)===secret,'recovery changed data secret')
  console.log('PASS recovery: local-only controls, protected settings, export, code rotation, stale request refusal, administrator sessions invalidated')

  // Alter only the stopped synthetic copy. This simulates an inaccessible local envelope, not a real machine change.
  await a.exit()
  const damaged=protectedConfig()
  damaged.APP_SECRET_DPAPI=randomBytes(256).toString('base64')
  fs.writeFileSync(file,JSON.stringify(damaged))
  const lockedText=snapshot()
  a=launch(dir);panel=await a.panel('');view=await read(panel)
  assert(view.locked && !view.first && !view.running && redacted(JSON.stringify(view)),'unavailable DPAPI must lock, never reinitialize')
  await reset(random(),finalPassword,rebound,403)
  assert(snapshot()===lockedText,'failed unlock changed credentials')
  assert((await reset(replacement,finalPassword,rebound)).ok,'local recovery did not unlock')
  view=await read(panel)
  assert(!view.locked && view.running && view.protectedSecret && await tools.openLocal(protectedConfig().APP_SECRET_DPAPI)===secret,'local envelope not rebound')
  await grants(api,updated,401)
  const restored=await login(api,finalPassword)
  assert((await grants(api,restored)).fingerprint===fingerprint,'same-device recovery changed fingerprint')
  await a.exit()
  a=launch(dir,'boot-tray');await a.next('state','running')
  assert((await grants(api,restored)).fingerprint===fingerprint,'rebound credential failed restart')
  await a.exit()
  assert(redacted(fs.readFileSync(path.join(dir,'logs','service.log'),'utf8')),'recovery leaked into log')
  const prior=protectedConfig();prior.APP_SECRET_DPAPI=randomBytes(256).toString('base64')
  fs.writeFileSync(file,JSON.stringify(prior))
  a=launch(dir);panel=await a.panel('');view=await read(panel)
  assert(view.locked&&!view.running)
  await panel('unlock',{revision:view.revision,currentPassword:random()},403)
  assert((await panel('unlock',{revision:view.revision,currentPassword:finalPassword})).ok)
  assert((await read(panel)).running&&await tools.openLocal(protectedConfig().APP_SECRET_DPAPI)===secret)
  assert((await grants(api,await login(api,finalPassword))).fingerprint===fingerprint)
  await a.exit()
  console.log('PASS password-only rebind of inaccessible Windows protection without changing the administrator password')
  console.log('PASS recovery: simulated inaccessible DPAPI, wrong code refused, local rebind, stable restart and unchanged data key')

  // New install, no copied database, config, pairing or other data. Import only the test recovery file.
  const empty=copy('恢复文件验收'),otherPort=await freePort(),otherFile=path.join(empty,'config','portable.json')
  assert(otherPort>0 && otherPort!==8787 && origin(otherPort)===`http://127.0.0.1:${otherPort}`,'fresh loopback port required')
  const b=launch(empty),fresh=await b.panel(''),initial=await read(fresh)
  const fields={HOST:local,APP_PORT:otherPort,ADMIN_PASSWORD:random()}
  const options={newCode:random(),protect:false,backup,passphrase}
  assert(initial.first && !fs.existsSync(otherFile),'expected blank import target')
  await save(fresh,initial,fields,'',{...options,passphrase:random()},403)
  assert(!fs.existsSync(otherFile) && (await read(fresh)).first,'wrong passphrase wrote config')
  await save(fresh,initial,fields,'',options)
  const imported=JSON.parse(fs.readFileSync(otherFile,'utf8'))
  assert(imported.APP_SECRET===secret && imported.RECOVERY && !imported.APP_SECRET_DPAPI,'import did not restore expected secret')
  const otherApi=origin(otherPort)+'/api'
  const otherAdmin=await login(otherApi,fields.ADMIN_PASSWORD)
  assert((await grants(otherApi,otherAdmin)).fingerprint!==fingerprint,'key import cloned a device identity')
  await b.exit()
  console.log('PASS recovery: incorrect export passphrase leaves fresh setup unchanged; import restores only the app secret')
}
