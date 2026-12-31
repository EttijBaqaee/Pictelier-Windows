import fs from 'node:fs'
import path from 'node:path'
import Fastify from 'fastify'
import cors from '@fastify/cors'
import multipart from '@fastify/multipart'
import fastifyStatic from '@fastify/static'
import sharp from 'sharp'
import { appConfig } from './config.js'
import type { AppDatabase } from './lib/db.js'
import { initializeStartupDatabase } from './startupDatabase.js'
import { TaskEventBus } from './lib/eventBus.js'
import { getBackupJobState, getMaintenanceMessage, hasActiveWriters, recoverInterruptedMaintenance, storageLock, trackWrite } from './lib/maintenance.js'
import { checkDataSecret, checkPortableAdmin, portable, portableKey } from './lib/portable.js'
import { retireOldCredentials } from './lib/syncSlots.js'
import { receiving } from './lib/submissions.js'
import { TaskWorker } from './lib/taskWorker.js'
import { publicReferenceRoutes } from './lib/publicReferenceImages.js'
import { recoverKieNetworkFailedTasks } from './lib/kieFailedTaskRecover.js'
import { canAccessTask, getAuthContext } from './lib/auth.js'
import { authRoutes } from './routes/auth.js'
import { metaRoutes } from './routes/meta.js'
import { settingsBusy, settingsRoutes } from './routes/settings.js'
import { taskRoutes } from './routes/tasks.js'
import { renderWebIndexHtml } from './lib/webAssets.js'
import { createSyncGateway } from './lib/syncChannel.js'
import { cleanupDeletedTaskMediaDirectories } from './lib/mediaCleanup.js'
import { deduplicateStoredInputImages } from './lib/inputImageStorage.js'

declare module 'fastify' {
  interface FastifyInstance {
    config: typeof appConfig
    db: AppDatabase
    taskEvents: TaskEventBus
    taskWorker: TaskWorker
  }
}

if (portable && !process.send) throw new Error('请通过 Pictelier.exe 启动便携版')
if (portable) process.once('disconnect', () => process.exit(0))
const desktopPipe = portable ? process.env.PICTELIER_DESKTOP_PIPE : ''
const desktopToken = process.env.PICTELIER_DESKTOP_TOKEN
if (desktopPipe && (!/^pictelier-[0-9a-f]{32}$/.test(desktopPipe) || !/^[0-9a-f]{64}$/.test(desktopToken ?? ''))) throw new Error('Invalid private transport')
delete process.env.PICTELIER_DESKTOP_TOKEN
let activated = !portable
const app = Fastify({
  logger: portable ? { level: 'warn', redact: ['req.headers', 'req.url', 'req.body'] } : true,
  trustProxy: appConfig.trustedProxies,
  bodyLimit: 4 * 1024 * 1024 * 1024,
})

// Importing appConfig completes both credential checks first. Database checks
// must finish before media maintenance, task workers, routes, or recovery start.
app.decorate('config', appConfig)
if (portable) app.addHook('onRequest', async (req, reply) => {
  if (desktopPipe) {
    if (req.headers['x-pictelier-desktop'] !== desktopToken) return reply.code(403).send({ message:'仅限此实例的桌面客户端' })
    delete req.headers['x-pictelier-desktop']
    if (req.url.startsWith(`${appConfig.apiBasePath}/api/auth/code/`)) return reply.code(403).send({message:'桌面端仅允许管理员登录'})
  }
  if (!activated) return reply.code(503).send({ message: '绘坊正在启动，请稍候。' })
})
// Browser resources stay local. The server still checks for application
// updates and contacts the providers explicitly configured by the operator.
app.addHook('onSend', async (_request, reply, payload) => {
  if (String(reply.getHeader('content-type') ?? '').startsWith('text/html')) {
    reply.header('Content-Security-Policy', "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; connect-src 'self' data: blob:; img-src 'self' data: blob:; media-src 'self' data: blob:; font-src 'self' data:; worker-src 'self' blob:; object-src 'none'; base-uri 'self'")
    reply.header('X-DNS-Prefetch-Control', 'off')
    reply.header('Referrer-Policy', 'no-referrer')
  }
  return payload
})
if (process.env.PICTELIER_DATA_PREFLIGHT_FAILED === '1') {
  const { pauseForStartupFailure } = await import('./startupConfiguration.js')
  await pauseForStartupFailure([{
    zh: '数据目录或 SQLite 文件未通过读写及文件类型检查，未打开数据库。',
    en: 'Data directory or SQLite file access/type checks failed. No database was opened.',
  }], appConfig, 'database_open')
}
app.decorate('db', await initializeStartupDatabase(appConfig))
if (portable) {
  storageLock.active = true
  try { checkDataSecret(app) } catch {
    process.send?.({ type: 'startup-error', message: '数据目录与 APP_SECRET 不匹配，请使用该目录原来的数据密钥。' })
    app.db.sqlite.close()
    throw new Error('PORTABLE_DATA_CHECK_FAILED')
  }
}
recoverInterruptedMaintenance(app)

for (const dir of [
  appConfig.dataDir,
  appConfig.backupsDir,
  appConfig.backupImportsDir,
  appConfig.mediaDir,
  appConfig.uploadsDir,
  appConfig.masksDir,
  appConfig.outputsDir,
  appConfig.thumbsDir,
]) {
  fs.mkdirSync(dir, { recursive: true })
}

const inputStorage = await deduplicateStoredInputImages(app.db, appConfig.mediaDir)
if (inputStorage.scanned || inputStorage.missing || inputStorage.skipped || inputStorage.recoveredTemporaryLinks) {
  app.log.info(inputStorage, '已检查历史输入图并合并重复文件')
}
try {
  const removed = await cleanupDeletedTaskMediaDirectories(appConfig.mediaDir, (taskId) => app.db.taskExists(taskId))
  if (removed) app.log.info({ removed }, '已清理已删除任务遗留的空目录')
} catch (error) {
  app.log.warn({ err: error }, '清理历史任务空目录失败')
}
app.decorate('taskEvents', new TaskEventBus())
app.decorate('taskWorker', new TaskWorker(app.db, app.taskEvents, {
  appSecret: appConfig.appSecret,
  mediaDir: appConfig.mediaDir,
  referenceBasePath: appConfig.referenceBasePath,
  outputsDir: appConfig.outputsDir,
  thumbsDir: appConfig.thumbsDir,
  maxConcurrentTasks: app.db.getDistributionSettings().maxConcurrentTasks,
}))

if (appConfig.accessLogVerbose) {
  app.addHook('onRequest', async (request) => {
    if (appConfig.accessLogMediaOnly && !request.url.startsWith(`${appConfig.mediaBasePath}/media/`)
      && !request.url.startsWith(`${appConfig.referenceBasePath}/references/`)) return

    request.log.info({
      type: 'access-request',
      method: request.method,
      url: request.url,
      ip: request.ip,
      hostname: request.hostname,
      cfConnectingIp: request.headers['cf-connecting-ip'] ?? null,
      xForwardedFor: request.headers['x-forwarded-for'] ?? null,
      xRealIp: request.headers['x-real-ip'] ?? null,
      cfRay: request.headers['cf-ray'] ?? null,
      userAgent: request.headers['user-agent'] ?? null,
      referer: request.headers.referer ?? null,
      range: request.headers.range ?? null,
      accept: request.headers.accept ?? null,
    }, '访问开始')
  })

  app.addHook('onResponse', async (request, reply) => {
    if (appConfig.accessLogMediaOnly && !request.url.startsWith(`${appConfig.mediaBasePath}/media/`)
      && !request.url.startsWith(`${appConfig.referenceBasePath}/references/`)) return

    request.log.info({
      type: 'access-response',
      method: request.method,
      url: request.url,
      ip: request.ip,
      statusCode: reply.statusCode,
      responseTimeMs: reply.elapsedTime,
      contentLength: reply.getHeader('content-length') ?? null,
    }, '访问结束')
  })
}

const backupRoutes = new Set(['import', 'import-from-server', 'merge', 'merge-from-server', 'export/start'].map(name => `${appConfig.apiBasePath}/api/admin/data/${name}`))
backupRoutes.add(`${appConfig.apiBasePath}/api/admin/instance-sync/start`)
app.addHook('preHandler', async (request, reply) => {
  const maintenance = getBackupJobState(app)
  const isReadOnlyMethod = request.method === 'GET' || request.method === 'HEAD' || request.method === 'OPTIONS'
  const route = request.routeOptions.url ?? ''
  const syncing = maintenance.active && maintenance.operation?.startsWith('instance_sync_') && !storageLock.active
  const isMaintenanceExempt = route === `${appConfig.apiBasePath}/api/auth/admin/login`
    || (syncing && route === `${appConfig.apiBasePath}/api/auth/code/login`)
    || (syncing && maintenance.operation === 'instance_sync_send' && route === `${appConfig.apiBasePath}/api/admin/instance-sync/policy`)
    || (syncing && maintenance.operation === 'instance_sync_send' && route === `${appConfig.apiBasePath}/api/admin/instance-sync/upload-limit`)
    || route === `${appConfig.apiBasePath}/api/auth/logout`
    || route === `${appConfig.apiBasePath}/api/admin/data/stop`
    || route === `${appConfig.apiBasePath}/api/admin/instance-sync/stop`
    || route === `${appConfig.apiBasePath}/api/admin/instance-sync/cancel-reservation`
    || (route === `${appConfig.apiBasePath}/api/admin/instance-sync/source-pause` && maintenance.operation === 'instance_sync_send')
    || (route === `${appConfig.apiBasePath}/api/admin/instance-sync/revoke` && maintenance.operation === 'instance_sync_send')
  if (maintenance.active && route === `${appConfig.apiBasePath}/api/admin/data/export/start`) {
    return reply.code(409).send({ code: 'BACKUP_BUSY', message: '已有维护操作先开始，本次备份已取消，未加入队列' })
  }

  if ((maintenance.active || storageLock.active) && !isReadOnlyMethod && !isMaintenanceExempt) {
    reply.code(503).header('Retry-After', '3')
    return reply.send({ message: getMaintenanceMessage() })
  }
  if (!isReadOnlyMethod && !isMaintenanceExempt && !backupRoutes.has(route)) trackWrite(app, request, reply.raw)

  if (!request.url.startsWith(`${appConfig.mediaBasePath}/media/`)) return

  reply.header('Cache-Control', 'private, no-store')
  reply.header('Vary', 'Cookie')

  const url = new URL(request.url, 'http://local')
  const relativePath = decodeURIComponent(url.pathname.slice(`${appConfig.mediaBasePath}/media/`.length))
  const image = app.db.getTaskImageByFilePath(relativePath)
  if (!image) {
    reply.code(404)
    return reply.send({ message: '图片不存在' })
  }

  if (image.mimeType === 'image/svg+xml') {
    reply.header('Content-Security-Policy', "default-src 'none'; style-src 'unsafe-inline'; sandbox")
    reply.header('X-Content-Type-Options', 'nosniff')
  }
  const auth = await getAuthContext(app, request)
  if (!auth) {
    reply.code(401)
    return reply.send({ message: '请先登录' })
  }

  if (!canAccessTask(auth, image)) {
    reply.code(403)
    return reply.send({ message: '无权访问该图片' })
  }

  // Some Windows installations have no WIC WebP decoder. Only transform a
  // stored thumbnail, never the requested original or ordinary web requests.
  if (portable && auth.role === 'admin' && request.method === 'GET' && url.searchParams.get('desktopThumb') === 'png'
    && image.kind === 'thumb' && image.mimeType === 'image/webp' && /^thumbs\/[\w-]+\/[\w.-]+\.webp$/i.test(relativePath)) {
    try {
      const file = await fs.promises.realpath(path.join(appConfig.mediaDir, image.filePath))
      const root = await fs.promises.realpath(appConfig.mediaDir)
      if (path.relative(root, file).split(path.sep).join('/') !== relativePath) return reply.code(404).send({ message: '缩略图不存在' })
      const png = await sharp(file, { limitInputPixels: 2048 * 2048 }).resize({ width: 330, withoutEnlargement: true })
        .png({ compressionLevel: 1 }).toBuffer()
      return reply.type('image/png').send(png)
    } catch { return reply.code(422).send({ message: '缩略图无法解码' }) }
  }
})

const syncGateway = createSyncGateway(app)
await app.register(cors, {
  origin: appConfig.corsOrigin === '*' ? true : appConfig.corsOrigin,
})

await app.register(multipart, {
  limits: {
    fileSize: 4 * 1024 * 1024 * 1024,
    files: 32,
  },
})

await app.register(fastifyStatic, {
  root: appConfig.mediaDir,
  prefix: `${appConfig.mediaBasePath}/media/`,
  cacheControl: false,
  setHeaders: (response) => {
    response.header('Cache-Control', 'private, no-store')
    response.header('Vary', 'Cookie')
  },
})

const webIndexPath = path.join(appConfig.webDistDir, 'index.html')
const webIndexHtml = !desktopPipe && fs.existsSync(webIndexPath)
  ? renderWebIndexHtml(fs.readFileSync(webIndexPath, 'utf8'), appConfig)
  : null
if (webIndexHtml) {
  await app.register(fastifyStatic, {
    root: path.join(appConfig.webDistDir, 'assets'),
    prefix: `${appConfig.assetsBasePath}/assets/`,
    decorateReply: false,
    wildcard: false,
    index: false,
    maxAge: 31536000000,
    immutable: true,
  })

  await app.register(fastifyStatic, {
    root: appConfig.webDistDir,
    prefix: `${appConfig.basePath}/`,
    decorateReply: false,
    wildcard: false,
    globIgnore: ['**/index.html', 'assets/**', '**/assets/**'],
    index: false,
    setHeaders: (res, filePath) => {
      const filename = path.basename(filePath)
      if (filename === 'agent.md') {
        res.header('Content-Type', 'text/markdown; charset=utf-8')
        res.header('Cache-Control', 'no-cache')
        res.header('X-Content-Type-Options', 'nosniff')
        return
      }
      if (filename === 'index.html' || filename === 'sw.js' || filename === 'manifest.webmanifest') {
        res.header('Cache-Control', 'no-store, no-cache, max-age=0, must-revalidate')
        return
      }

      if (filePath.includes(`${path.sep}assets${path.sep}`)) {
        res.header('Cache-Control', 'public, max-age=31536000, immutable')
      }
    },
  })

  app.get(`${appConfig.basePath}/index.html`, async (_request, reply) => {
    reply.header('Cache-Control', 'no-store, no-cache, max-age=0, must-revalidate')
    return reply.type('text/html; charset=utf-8').send(webIndexHtml)
  })

  app.get(`${appConfig.basePath}/`, { exposeHeadRoute: false }, async (_request, reply) => {
    reply.header('Cache-Control', 'no-store, no-cache, max-age=0, must-revalidate')
    return reply.type('text/html; charset=utf-8').send(webIndexHtml)
  })
}

const { syncServerPath } = syncGateway
if (webIndexHtml && appConfig.basePath && appConfig.basePath !== syncServerPath) app.get(appConfig.basePath, async (_request, reply) => reply.redirect(`${appConfig.basePath}/`))

app.get(`${appConfig.healthBasePath}/health/`, async () => ({ ok: true, now: new Date().toISOString() }))

app.get(`${appConfig.healthBasePath}/health`, async () => ({
  ok: true,
  now: new Date().toISOString(),
}))

if (!desktopPipe) await app.register(publicReferenceRoutes)
await app.register(authRoutes, { prefix: appConfig.apiBasePath })
await app.register(settingsRoutes, { prefix: appConfig.apiBasePath, syncGateway })
await app.register(taskRoutes, { prefix: appConfig.apiBasePath })
await app.register(metaRoutes, { prefix: appConfig.apiBasePath })

if (webIndexHtml) {
  app.get(`${appConfig.basePath}/*`, async (request, reply) => {
    const accept = request.headers.accept ?? ''
    const requestPath = new URL(request.url, 'http://local').pathname
    const localPath = requestPath.slice(appConfig.basePath.length)
    const backendRoots = [
      `${appConfig.apiBasePath}/api`,
      `${appConfig.mediaBasePath}/media`,
      `${appConfig.referenceBasePath}/references`,
      `${appConfig.healthBasePath}/health`,
      syncServerPath,
      `${appConfig.assetsBasePath}/assets`,
    ]
    const isBackendPath = backendRoots.some((root) => requestPath === root || requestPath.startsWith(`${root}/`))
    if (isBackendPath || /^\/(api|media|references|health|syncserver)(\/|$)/.test(localPath) || /(?:^|\/)assets(?:\/|$)/.test(requestPath) || !accept.includes('text/html')) {
      return reply.code(404).send({ message: '未找到资源' })
    }
    reply.header('Cache-Control', 'no-store, no-cache, max-age=0, must-revalidate')
    return reply.type('text/html; charset=utf-8').send(webIndexHtml)
  })
}

app.setErrorHandler((error, request, reply) => {
  const sync = request.url.startsWith(`${appConfig.apiBasePath}/api/admin/instance-sync/`)
  if (!sync) app.log.error(error)
  const declaredStatus = error && typeof error === 'object' && 'statusCode' in error ? Number(error.statusCode) : 0
  const statusCode = declaredStatus >= 400 && declaredStatus <= 599 ? declaredStatus : reply.statusCode >= 400 ? reply.statusCode : 400
  if (sync && (error instanceof SyntaxError || (error instanceof Error && ('code' in error || error.name === 'ZodError')))) {
    return reply.code(statusCode).send({ message: '同步槽位参数无效' })
  }
  reply.code(statusCode).send({
    message: error instanceof Error ? error.message : '未知错误',
  })
})

// Keep pending tasks and outbound sync asleep until Windows has accepted the
// candidate configuration. A failed bind or file rename must not erase grants.
if (portable) {
  if (desktopPipe) await app.listen({path:`\\\\.\\pipe\\${desktopPipe}`})
  else await app.listen({ port: appConfig.port, host: appConfig.host, ipv6Only: false })
  app.db.sqlite.exec('BEGIN IMMEDIATE')
  try {
    checkDataSecret(app, true)
    portableKey(app, process.env.PICTELIER_NEW_INSTANCE === '1')
    checkPortableAdmin(app)
    retireOldCredentials(app)
    await new Promise<void>((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('Activation timeout')), 10000)
      process.once('message', msg => {
        clearTimeout(timer)
        if (msg === 'activate') resolve()
        else reject(new Error('Activation cancelled'))
      })
      process.send?.({type:'prepared'})
    })
    app.db.sqlite.exec('COMMIT')
    activated = true
    storageLock.active = false
  } catch {
    if (app.db.sqlite.inTransaction) app.db.sqlite.exec('ROLLBACK')
    process.send?.({ type:'startup-error', message:'无法启用本机身份。请检查 Windows 数据保护服务、数据目录和程序文件。' })
    app.db.sqlite.close()
    throw new Error('PORTABLE_IDENTITY_ERROR')
  }
}

for (const task of app.db.listActiveTasks()) {
  app.taskWorker.enqueue(task.id)
}

// 启动后自动重拉 Kie 网络失败任务（兼容已落库 taskId / 结果 URL 的历史失败单）
storageLock.recoveries++
void recoverKieNetworkFailedTasks({
  pool: app.taskWorker.pool,
  db: app.db,
  taskEvents: app.taskEvents,
  appSecret: appConfig.appSecret,
  mediaDir: appConfig.mediaDir,
  outputsDir: appConfig.outputsDir,
  thumbsDir: appConfig.thumbsDir,
  limit: 300,
}).then((result) => {
  app.log.info({
    type: 'kie-failed-recover',
    total: result.total,
    recovered: result.recovered,
    skipped: result.skipped,
    failed: result.failed,
    items: result.items,
  }, 'Kie 网络失败任务恢复完成')
}).catch((error) => {
  app.log.error({ err: error }, 'Kie 网络失败任务恢复异常')
}).finally(() => { storageLock.recoveries-- })

if (!portable) await app.listen({
  port: appConfig.port,
  host: appConfig.host,
})

if (portable) {
  process.on('message', async (message: unknown) => {
    if (message !== 'stop') return
    const { runningCount, pendingCount } = app.taskWorker.getSnapshot()
    // Report only aggregate activity over the private IPC channel. There is no
    // gap between this check and locking writes / dispatch on an idle server.
    const maintenance = storageLock.active || !!storageLock.recoveries || getBackupJobState(app).active
    const activity = { running: runningCount, queued: pendingCount, uploading: receiving.size,
      exporting: settingsBusy(), maintenance, writing: hasActiveWriters(app) }
    if (Object.values(activity).some(Boolean) || app.db.listActiveTasks().length) {
      process.send?.({type:'busy', activity})
      return
    }
    storageLock.active = true
    app.taskWorker.setDispatchPaused(true)
    const closing = app.close()
    app.server.closeAllConnections()
    await closing
    if (app.db.sqlite.open) app.db.sqlite.close()
    process.exit(0)
  })
  process.send?.({ type: 'ready' })
}
