// Local credentials only. Neither the recovery code nor the backup passphrase is stored.
import { createCipheriv, createDecipheriv, randomBytes, scryptSync } from 'node:crypto'
import { spawnSync } from 'node:child_process'
import path from 'node:path'

const codeKind = 'pictelier-recovery-code'
const fileKind = 'pictelier-key'
const passwordKind = 'pictelier-admin-unlock'
const limit = 16 * 1024
const device = path.join(import.meta.dirname, 'Device.exe')

// Never forward native, parser, crypto or child-process diagnostics to the RPC client.
function guarded(status, message, action) {
  try { return action() }
  catch { throw Object.assign(new Error(message), { safe: true, status }) }
}
function requireValid(ok) {
  if (!ok) throw new Error('Invalid recovery input')
}
function checkSecret(secret) {
  requireValid(typeof secret === 'string' && secret.length <= 2048 && secret.isWellFormed() && /^[^\s\x00-\x1f]{8,1024}$/u.test(secret))
  return secret
}
function decodeSecret(bytes) {
  return checkSecret(new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes))
}
function base64(text, min, max = min) {
  requireValid(typeof text === 'string' && text.length <= Math.ceil(max / 3) * 4)
  const bytes = Buffer.from(text, 'base64')
  requireValid(bytes.length >= min && bytes.length <= max && bytes.toString('base64') === text)
  return bytes
}

function keyFor(kind, credential, salt) {
  requireValid(typeof credential === 'string' && credential.length <= 2048 && credential.isWellFormed())
  if (kind === codeKind) {
    // 256 independent random bits supplied by the native generator, not a user PIN.
    const hex = credential.replace(/[\s-]/gu, '')
    requireValid(/^[a-f0-9]{64}$/i.test(hex) && !/^0+$/.test(hex))
    return Buffer.from(hex, 'hex')
  }
  if (kind === passwordKind) checkSecret(credential)
  else {
    const n = [...credential].length
    requireValid(kind === fileKind && n >= 12 && n <= 1024 && credential.trim() && !credential.includes('\0'))
  }
  return scryptSync(credential, salt, 32, { N: 131072, r: 8, p: 1, maxmem: 192 * 1024 * 1024 })
}
function header(kind, salt) {
  return { kind, version: 1, cipher: 'aes-256-gcm', kdf: kind === codeKind ? 'raw-256' : 'scrypt-131072-8-1', salt: salt.toString('base64') }
}
function seal(kind, secret, credential) {
  checkSecret(secret)
  if (kind !== passwordKind) requireValid(credential !== secret)
  const salt = kind === codeKind ? Buffer.alloc(0) : randomBytes(16)
  const meta = header(kind, salt)
  const iv = randomBytes(12)
  const key = keyFor(kind, credential, salt)
  try {
    const cipher = createCipheriv('aes-256-gcm', key, iv, { authTagLength: 16 })
    cipher.setAAD(Buffer.from(JSON.stringify(meta)))
    const data = Buffer.concat([cipher.update(secret, 'utf8'), cipher.final()])
    return JSON.stringify({ ...meta, iv: iv.toString('base64'), data: data.toString('base64'), tag: cipher.getAuthTag().toString('base64') })
  } finally { key.fill(0) }
}
function unseal(kind, text, credential) {
  requireValid(typeof text === 'string' && text.length <= limit && Buffer.byteLength(text) <= limit)
  // v1 is compact UTF-8 JSON with fixed field order. Accept a BOM and final newline,
  // but reject duplicate/unknown keys, unexpected algorithms and noncanonical encodings.
  const raw = text.replace(/^\uFEFF/, '').replace(/\r?\n$/, '')
  const item = JSON.parse(raw)
  const salt = base64(item.salt, kind === codeKind ? 0 : 16)
  const meta = header(kind, salt)
  const iv = base64(item.iv, 12)
  const data = base64(item.data, 8, 4096)
  const tag = base64(item.tag, 16)
  requireValid(raw === JSON.stringify({ ...meta, iv: item.iv, data: item.data, tag: item.tag }))
  const key = keyFor(kind, credential, salt)
  let clear
  try {
    const cipher = createDecipheriv('aes-256-gcm', key, iv, { authTagLength: 16 })
    cipher.setAAD(Buffer.from(JSON.stringify(meta)))
    cipher.setAuthTag(tag)
    clear = cipher.update(data)
    requireValid(cipher.final().length === 0)
    return decodeSecret(clear)
  } finally { clear?.fill(0); key.fill(0) }
}

export function wrapCode(secret, code) {
  return guarded(400, '无法创建恢复码，请重新生成并确认应用密钥格式。', () => seal(codeKind, secret, code))
}
export function openCode(envelope, code) {
  return guarded(403, '恢复码不正确、已失效或与本实例不匹配。', () => unseal(codeKind, envelope, code))
}
export function wrapPassword(secret, password) {
  return guarded(400, '无法建立管理员密码保护。请确认密码为 8–1024 个字符，不含空白或控制字符。', () => seal(passwordKind, secret, password))
}
export function openPassword(envelope, password) {
  return guarded(403, '管理员密码不正确或无法解锁此配置。', () => unseal(passwordKind, envelope, password))
}
export function backupSecret(secret, passphrase) {
  return guarded(400, '无法导出恢复文件。请使用独立的 12–1024 字符非空口令，不能与应用密钥相同。', () => seal(fileKind, secret, passphrase))
}
export function restoreSecret(text, passphrase) {
  return guarded(403, '恢复文件格式不支持、已损坏或恢复口令不正确。', () => unseal(fileKind, text, passphrase))
}

function invokeDevice(action, input) {
  const result = spawnSync(device, [action], {
    input: input + '\n', encoding: 'utf8', windowsHide: true, timeout: 12000, maxBuffer: 32768
  })
  requireValid(!result.error && result.status === 0)
  return result.stdout.replace(/\r?\n$/, '')
}
function unlock(box) {
  base64(box, 16, 8192)
  const plain = base64(invokeDevice('secret-open', box), 8, 4096)
  try { return decodeSecret(plain) } finally { plain.fill(0) }
}
export function sealLocal(secret) {
  return guarded(400, 'Windows 本机保护不可用或验证失败。未改为明文保存。', () => {
    const input = Buffer.from(checkSecret(secret), 'utf8')
    try {
      const box = invokeDevice('secret-seal', input.toString('base64'))
      requireValid(unlock(box) === secret)
      return box
    } finally { input.fill(0) }
  })
}
export function openLocal(box) {
  return guarded(403, '当前 Windows 账户无法解锁应用密钥。请使用原账户、恢复码或加密恢复文件。', () => unlock(box))
}
