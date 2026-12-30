import fs from 'node:fs'
import path from 'node:path'
import { isIP } from 'node:net'
import { randomUUID } from 'node:crypto'
import { passwordRecord } from '../server/dist/lib/portable.js'
import { openLocal, openCode, openPassword, sealLocal, wrapCode, wrapPassword } from './recovery.mjs'

export const core = path.dirname(import.meta.dirname)
export const root = path.dirname(core)
export const configDir = path.join(root, 'config')
const file = path.join(configDir, 'portable.json')
export const defaults = {
  INSTANCE_NAME: 'Pictelier 绘坊', WEB_ENABLED: true, HOST: '0.0.0.0', APP_PORT: 8787, APP_DATA_DIR: '.\\data',
  APP_BASE_PATH: '', ASSETS_BASE_PATH: '', API_BASE_PATH: '', MEDIA_BASE_PATH: '', REFERENCE_BASE_PATH: '', HEALTH_BASE_PATH: '', SYNCSERVER_BASE_PATH: '',
  TRUSTED_PROXIES: '', ALLOW_SYNC_SOURCE: 'no', CORS_ORIGIN: '*', UPLOAD_MAX_FILE_MB: 32, UPLOAD_MAX_TOTAL_MB: 128,
  AUTO_OPEN: true, RESTART_ON_FAILURE: true, MEM_LIMIT_MB: 1536, PIDS_LIMIT: 128,
  HEALTH_INTERVAL_SEC: 20, HEALTH_TIMEOUT_SEC: 5, HEALTH_RETRIES: 3, HEALTH_START_PERIOD_SEC: 30,
  LOG_MAX_MB: 10, LOG_MAX_FILES: 3,
}
const ranges = { APP_PORT: [1,65535], UPLOAD_MAX_FILE_MB:[1,1024], UPLOAD_MAX_TOTAL_MB:[1,2048],
  MEM_LIMIT_MB:[512,65536,true], PIDS_LIMIT:[8,4096,true], HEALTH_INTERVAL_SEC:[5,3600], HEALTH_TIMEOUT_SEC:[1,120],
  HEALTH_RETRIES:[1,20], HEALTH_START_PERIOD_SEC:[0,600], LOG_MAX_MB:[1,512], LOG_MAX_FILES:[1,30] }
export const fail = (message, status = 400) => {throw Object.assign(new Error(message), {safe:true, status})}
export const message = e => e?.safe ? e.message : '操作失败。请检查文件权限、剩余空间和程序完整性。'
export const prefix = value => value.split('/').filter(Boolean).join('/')
export const base = cfg => `http://127.0.0.1:${cfg.APP_PORT}/`
export const home = cfg => base(cfg) + (prefix(cfg.APP_BASE_PATH) ? prefix(cfg.APP_BASE_PATH)+'/' : '')
export const dataPath = cfg => path.resolve(root, cfg.APP_DATA_DIR)
export const publicFields = cfg => Object.fromEntries(Object.keys(defaults).map(k => [k, cfg[k]]))
const privatePath = (inner, outer) => {
  const rel = path.relative(outer,inner)
  return !rel || (!rel.startsWith('..'+path.sep) && rel !== '..' && !path.isAbsolute(rel))
}
function checkDirectory(value) {
  if (!value || value !== value.trim() || /^[\\/]/.test(value) || /^[A-Za-z]:(?![\\/])/.test(value) || /[:<>"|?*]/.test(value.replace(/^[A-Za-z]:/,'')) ||
      value.split(/[\\/]/).some(s => s !== '.' && s !== '..' && (/[. ]$/.test(s) || /^(con|prn|aux|nul|com\d|lpt\d)(\.|$)/i.test(s)))) {
    fail('APP_DATA_DIR 请填写本机专用文件夹，例如 .\\data 或 D:\\PictelierData。')
  }
  const target = path.resolve(root, value)
  if (target === path.parse(target).root || privatePath(root,target) || [core,configDir,path.join(root,'logs')].some(d => privatePath(target,d))) {
    fail('APP_DATA_DIR 不能放在程序、配置、日志目录内或指向磁盘根目录。')
  }
  return target
}
export function prepareDirectory(cfg) {
  const target = checkDirectory(cfg.APP_DATA_DIR)
  try {
    fs.mkdirSync(target,{recursive:true})
    const resolved = fs.realpathSync.native(target)
    if (path.relative(resolved,target) !== '' || !fs.statSync(resolved).isDirectory()) fail('APP_DATA_DIR 请使用真实的本机目录，勿使用链接或联接点。')
    for (const name of ['app.db','app.db-shm','app.db-wal','.pictelier-lock','media','backups','Pictelier.recovery']) {
      const item = fs.lstatSync(path.join(resolved,name),{throwIfNoEntry:false})
      if (item && (item.isSymbolicLink() || (['media','backups'].includes(name) ? !item.isDirectory() : !item.isFile()))) fail('数据目录含不安全的链接或文件类型异常。')
    }
    return resolved
  } catch(e) {if(e.safe)throw e;fail('APP_DATA_DIR 无法创建或读取，请使用有读写权限的本地目录。')}
}
function check(cfg,locked=false) {
  for (const [name,example] of Object.entries(defaults)) {
    const value = cfg[name]
    if (typeof value !== typeof example || (typeof value==='string' && (value.length>1024 || /[\x00-\x1f]/.test(value)))) fail(`${name} 的格式无效。`)
    if (name in ranges) {
      const [min,max,zero] = ranges[name]
      if (!(zero && value === 0) && (!Number.isInteger(value) || value<min || value>max)) fail(`${name} 需为 ${zero?'0 或 ':''}${min}–${max} 的整数。`)
    }
    if (name.endsWith('_BASE_PATH') && (!/^[a-zA-Z0-9_\-/]*$/.test(value) || /\/\//.test(value.replace(/^\/+|\/+$/g,'')))) fail(`${name} 只可使用英文字母、数字、短横线、下划线及斜线，不能包含空白或空路径段。`)
  }
  if (!cfg.INSTANCE_NAME.trim() || cfg.INSTANCE_NAME.length>48) fail('INSTANCE_NAME 需为 1–48 个字符。')
  const page = prefix(cfg.APP_BASE_PATH)
  for (const [key,name] of [['API','api'],['ASSETS','assets'],['MEDIA','media'],['REFERENCE','references'],['HEALTH','health'],['SYNCSERVER','syncserver']]) {
    const start = prefix(cfg[`${key}_BASE_PATH`] || (key==='ASSETS'?page:''))
    const route = [start,name].filter(Boolean).join('/')
    if (page===route || page.startsWith(route+'/')) fail(`APP_BASE_PATH 不能与 ${key}_BASE_PATH 下的 ${name} 路由重叠。`)
  }
  if (!['127.0.0.1','0.0.0.0','::'].includes(cfg.HOST) || !['yes','no'].includes(cfg.ALLOW_SYNC_SOURCE)) fail('HOST 或 ALLOW_SYNC_SOURCE 无效。')
  checkDirectory(cfg.APP_DATA_DIR)
  if (cfg.TRUSTED_PROXIES) for (const item of cfg.TRUSTED_PROXIES.split(',')) {
    const [ip,bits,...extra] = item.trim().split('/')
    const v = isIP(ip)
    if (!v || extra.length || ip.includes('%') || (bits!==undefined && (!/^[1-9]\d{0,2}$/.test(bits) || +bits>(v===4?32:128)))) fail('TRUSTED_PROXIES 仅接受逗号分隔的 IP 或受限 CIDR，不能信任全部来源。')
  }
  if (cfg.CORS_ORIGIN !== '*') {
    let url
    try {url = new URL(cfg.CORS_ORIGIN)} catch {}
    if (!url || !['http:','https:'].includes(url.protocol) || url.username || url.password || url.search || url.hash || url.pathname !== '/' || /\s/.test(cfg.CORS_ORIGIN)) fail('CORS_ORIGIN 请填写 * 或单个完整 HTTP(S) 来源，不含路径。')
    cfg.CORS_ORIGIN = url.origin
  }
  if (!locked && (typeof cfg.APP_SECRET !== 'string' || !cfg.APP_SECRET.isWellFormed() || !/^[^\s\x00-\x1f]{8,1024}$/u.test(cfg.APP_SECRET))) fail('APP_SECRET 需为 8–1024 个字符，不能含空白。')
  if (!/^[a-f0-9]{32}:[a-f0-9]{64}$/.test(cfg.PASSWORD_RECORD)) fail('管理员凭据记录损坏。')
  return cfg
}
export function assemble(values,old,confirmed,online) {
  if (!values || typeof values !== 'object' || typeof values.ADMIN_PASSWORD !== 'string' || typeof values.APP_SECRET !== 'string') fail('配置格式不完整。')
  if ((!old || values.ADMIN_PASSWORD) && (!values.ADMIN_PASSWORD.isWellFormed() || !/^[^\s\x00-\x1f]{8,1024}$/u.test(values.ADMIN_PASSWORD))) fail('ADMIN_PASSWORD 需为 8–1024 个字符，不能含空白。')
  const cfg = check({...publicFields(values), APP_SECRET: values.APP_SECRET || old?.APP_SECRET,
    PASSWORD_RECORD: values.ADMIN_PASSWORD ? passwordRecord(values.ADMIN_PASSWORD) : old?.PASSWORD_RECORD})
  // Keep existing installations readable, but never put a new database inside replaced program files.
  if (privatePath(dataPath(cfg),path.join(root,'licenses')) && (!old || path.relative(dataPath(old),dataPath(cfg)))) fail('APP_DATA_DIR 不能放在程序的 licenses 目录内。')
  if (old && path.relative(dataPath(old), dataPath(cfg)) !== '' && confirmed !== true) fail('APP_DATA_DIR 已切换。请确认不会自动搬移数据。')
  if (old && online && !path.relative(dataPath(old),dataPath(cfg)) && old.APP_SECRET !== cfg.APP_SECRET && fs.existsSync(path.join(dataPath(old),'app.db'))) fail('APP_SECRET 不能直接替换现有数据库的密钥。请沿用原密钥，或先切换到新的数据目录。')
  return cfg
}
export function load() {
  if (!fs.existsSync(file)) return null
  try {
    const c={WEB_ENABLED:true,SYNCSERVER_BASE_PATH:defaults.SYNCSERVER_BASE_PATH,...JSON.parse(fs.readFileSync(file,'utf8').replace(/^\uFEFF/,''))}
    if ('APP_SECRET_DPAPI' in c) {
      if ('APP_SECRET' in c || typeof c.APP_SECRET_DPAPI!=='string' || !c.APP_SECRET_DPAPI) throw Error()
      try { c.APP_SECRET=openLocal(c.APP_SECRET_DPAPI) } catch { return check(c,true) }
    }
    return check(c)
  }
  catch {fail('config\\portable.json 无法读取或格式错误，请恢复备份。未覆盖原配置。')}
}

// This envelope follows the database rather than the Windows installation.
// It contains neither the plaintext secret nor a password verifier or session.
const recoveryFile = dir => path.join(dir,'Pictelier.recovery')
function readEnvelope(target) {
  const st=fs.lstatSync(target,{throwIfNoEntry:false})
  if (!st) return null
  if (!st.isFile() || st.isSymbolicLink() || st.size>49152 || st.nlink!==1)
    fail('数据目录中的 Pictelier.recovery 文件异常，未覆盖。',409)
  try {
    const x=JSON.parse(fs.readFileSync(target,'utf8'))
    if (x.kind==='pictelier-recovery' && x.version===1 && typeof x.password==='string' && x.password && typeof x.code==='string' && x.code) return x
  } catch {}
  fail('数据目录中的恢复文件格式不正确，未覆盖。请先备份原目录。',409)
}

export function restoreDirectory(value,mode,credential) {
  if (typeof value!=='string') fail('请选择原数据目录副本。')
  const target=checkDirectory(value)
  if (privatePath(target,path.join(root,'licenses'))) fail('无法从程序目录内接入数据库。')
  // No mkdir, lease creation or database opening before the credential has been checked.
  const hint='请选择包含原数据库和 Pictelier.recovery 的完整数据目录副本。'
  const base=path.parse(target).root
  let current=base
  for (const part of path.relative(base,target).split(path.sep)) {
    current=path.join(current,part)
    const st=fs.lstatSync(current,{throwIfNoEntry:false})
    if (!st?.isDirectory() || st.isSymbolicLink()) fail(hint)
  }
  if (path.relative(fs.realpathSync.native(target),target)!=='') fail(hint)
  const db=fs.lstatSync(path.join(target,'app.db'),{throwIfNoEntry:false})
  if (!db?.isFile() || db.isSymbolicLink() || !db.size || db.nlink!==1) fail(hint)
  const x=readEnvelope(recoveryFile(target))
  if (!x) fail('未发现跨系统恢复文件。旧版请使用原应用密钥或独立恢复文件。')
  if (mode==='password') return openPassword(x.password,credential)
  if (mode==='code') return openCode(x.code,credential)
  fail('请选择原管理员密码或恢复码。')
}

export function secureConfig(next,old,password,newCode,protect) {
  const secret=next.APP_SECRET
  if (newCode) {
    next.RECOVERY=wrapCode(secret,newCode)
    if (openCode(next.RECOVERY,newCode)!==secret) fail('恢复码验证失败，未修改设置。')
  } else if (old?.RECOVERY) {
    // Rebinding a locked profile with the original password also proves key continuity.
    const prior=old.APP_SECRET ?? (old.PASSWORD_BACKUP && openPassword(old.PASSWORD_BACKUP,password))
    if (prior!==secret) fail('已有恢复码不能换绑另一把应用密钥。请在全新目录单独接入其他实例。',409)
    next.RECOVERY=old.RECOVERY
  }
  if (next.RECOVERY) {
    next.PASSWORD_BACKUP=wrapPassword(secret,password)
    if (openPassword(next.PASSWORD_BACKUP,password)!==secret) fail('跨系统恢复校验失败，未修改设置。')
  }
  if (protect) {
    if (!next.RECOVERY || !next.PASSWORD_BACKUP) fail('启用本机保护前请先保存跨系统恢复码。')
    next.APP_SECRET_DPAPI=sealLocal(secret)
  } else delete next.APP_SECRET_DPAPI
  return next
}

function stagedFile(target,content) {
  const candidate=path.join(path.dirname(target),`pending-${randomUUID()}.tmp`)
  const st=fs.lstatSync(target,{throwIfNoEntry:false})
  if (st && (!st.isFile() || st.isSymbolicLink() || st.nlink!==1 || st.size>262144)) fail('待保存的配置文件不是正常文件，未覆盖。',409)
  const previous=st ? fs.readFileSync(target) : null
  let committed=false
  try {fs.writeFileSync(candidate,content,{encoding:'utf8',flag:'wx',flush:true})}
  catch (error) {
    if (error.code!=='EEXIST') {try{fs.unlinkSync(candidate)}catch{}}
    throw error
  }
  return {
    commit(){fs.renameSync(candidate,target);committed=true},
    discard(){
      if (!committed) {try{fs.unlinkSync(candidate)}catch{};return}
      if (previous===null) fs.unlinkSync(target)
      else {fs.writeFileSync(candidate,previous,{flag:'wx',flush:true});fs.renameSync(candidate,target)}
    }
  }
}

export function stage(cfg) {
  const saved={...publicFields(cfg),PASSWORD_RECORD:cfg.PASSWORD_RECORD}
  if (cfg.APP_SECRET_DPAPI) saved.APP_SECRET_DPAPI=cfg.APP_SECRET_DPAPI
  else saved.APP_SECRET=cfg.APP_SECRET
  if (cfg.RECOVERY && cfg.PASSWORD_BACKUP) {
    saved.RECOVERY=cfg.RECOVERY
    saved.PASSWORD_BACKUP=cfg.PASSWORD_BACKUP
  } else if (cfg.APP_SECRET_DPAPI || cfg.RECOVERY || cfg.PASSWORD_BACKUP) fail('跨系统恢复凭据不完整，未覆盖原配置。',409)
  const profile=stagedFile(file,JSON.stringify(saved,null,2)+'\n')
  let fallback
  return {
    // Commit under the exclusive data lease only after database validation.
    commit(){
      if (saved.RECOVERY && saved.PASSWORD_BACKUP) {
        const target=recoveryFile(dataPath(cfg))
        readEnvelope(target)
        const bundle={kind:'pictelier-recovery',version:1,password:saved.PASSWORD_BACKUP,code:saved.RECOVERY}
        fallback=stagedFile(target,JSON.stringify(bundle)+'\n')
        fallback.commit()
      }
      profile.commit()
    },
    discard(){try{profile.discard()}finally{fallback?.discard()}}
  }
}
