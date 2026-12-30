import { createHash, createPrivateKey, hkdfSync, randomBytes, scryptSync, timingSafeEqual, type KeyObject } from 'node:crypto'
import { spawnSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import type { FastifyInstance } from 'fastify'
import { decryptText, encryptText } from './crypto.js'

export const portable = process.platform === 'win32' && process.env.PICTELIER_PORTABLE === '1'
export function passwordRecord(password: string) {
  const salt = randomBytes(16).toString('hex')
  return `${salt}:${scryptSync(password, salt, 32).toString('hex')}`
}
export function matchesPassword(password: string, record: string) {
  if (typeof password !== 'string' || password.length > 2048 || [...password].length > 1024 || !/^[0-9a-f]{32}:[0-9a-f]{64}$/.test(record)) return false
  const [salt, expected] = record.split(':')
  return timingSafeEqual(scryptSync(password, salt, 32), Buffer.from(expected, 'hex'))
}

type Context = Pick<FastifyInstance, 'db' | 'config'>
const helper = fileURLToPath(new URL('../../../portable/Device.exe', import.meta.url))
const identityKey = 'instance_sync_identity'
const keys = new WeakMap<Context['db'], { record: string, privateKey: KeyObject }>()
function device(action: 'open' | 'seal', bytes: string) {
  const result = spawnSync(helper, [action], { input: bytes + '\n', encoding: 'utf8', timeout: 12000, windowsHide: true, maxBuffer: 16384 })
  if (action === 'open' && result.status === 3) return null
  if (result.error || result.status !== 0 || !result.stdout.trim()) throw new Error('Windows 本机身份保护不可用，请检查系统和程序文件。')
  return result.stdout.trim()
}

// This verifier belongs to the data store, NOT the device identity. It is
// excluded from backups just like the local pairing state.
export function checkDataSecret(app: Context, initialize = false) {
  const name = 'instance_sync_portable_data_check'
  const check = app.db.getAppSetting<string>(name)
  if (check === null) {
    if (initialize) app.db.setAppSetting(name, encryptText('pictelier-data-v1', app.config.appSecret))
  }
  else if (decryptText(check, app.config.appSecret) !== 'pictelier-data-v1') throw new Error('数据密钥错误')
}

// Node imports Ed25519 seeds as RFC 8410 OneAsymmetricKey (PKCS#8).
// Use a separate machine-protected random seed per local database. Neither
// the administrator password nor any address or directory is a KDF input.
function signingKey(material: Buffer, secret: string) {
  if (material.length !== 48) throw new Error('同步身份格式无效')
  const random = material.subarray(0,32), salt = material.subarray(32)
  const salted = scryptSync(secret, salt, 32, {N:32768,r:8,p:1,maxmem:64*1024*1024})
  const seed = Buffer.from(hkdfSync('sha256',random,salted,'pictelier/portable/ed25519/v1',32))
  const der = Buffer.concat([Buffer.from('302e020100300506032b657004220420','hex'), seed])
  try { return createPrivateKey({key:der,format:'der',type:'pkcs8'}) }
  finally {material.fill(0);salted.fill(0);seed.fill(0);der.fill(0)}
}
export function portableKey(app: Context, rotate = false) {
  const { db } = app
  const record = db.getAppSetting<string>(identityKey)
  const cached = keys.get(db)
  if (!rotate && cached && record === cached.record) return cached.privateKey
  if (!rotate && record?.startsWith('win4:')) {
    const [,sum,box] = record.split(':')
    if (!box || createHash('sha256').update(box).digest('hex') !== sum) throw new Error('本机身份记录损坏')
    const seed = device('open', box)
    if (seed) {
      const privateKey = signingKey(Buffer.from(seed, 'base64'),app.config.appSecret)
      keys.set(db, {record, privateKey})
      return privateKey
    }
  }
  const material = Buffer.concat([randomBytes(32),randomBytes(16)])
  const payload = material.toString('base64')
  const box = device('seal', payload)
  if (!box || device('open', box) !== payload) throw new Error('无法验证 Windows 本机身份保护')
  const privateKey = signingKey(material,app.config.appSecret)
  const sealed = 'win4:' + createHash('sha256').update(box).digest('hex') + ':' + box
  db.sqlite.transaction(() => {
    db.setAppSetting(identityKey, sealed)
    db.sqlite.prepare("DELETE FROM app_settings WHERE key IN ('instance_sync_grants','instance_sync_slots','instance_sync_inbox','instance_sync_cooldowns')").run()
    db.sqlite.prepare('DELETE FROM auth_sessions').run()
  })()
  keys.set(db, {record: sealed, privateKey})
  if (record !== null) process.send?.({ type: 'device-changed' })
  return privateKey
}

export function checkPortableAdmin(app: Context) {
  const name = 'instance_sync_portable_admin_epoch'
  const epoch = createHash('sha256').update(app.config.adminPassword).digest('hex')
  if (app.db.getAppSetting(name) === epoch) return
  app.db.sqlite.transaction(() => {
    app.db.sqlite.prepare("DELETE FROM auth_sessions WHERE role='admin'").run()
    app.db.setAppSetting(name, epoch)
  })()
}
