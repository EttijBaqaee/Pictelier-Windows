// Synthetic, local-only performance fixture. Run by the hidden desktop test.
const fs = require('node:fs'), path = require('node:path'), assert = require('node:assert/strict')
const { createHash, randomUUID } = require('node:crypto')
const home = fs.realpathSync(__dirname)
assert.equal(path.basename(home), '绘坊 QA')
assert.match(path.basename(path.dirname(home)), /^smoke-[0-9a-f]{8}$/)
assert(fs.existsSync(path.join(home, '.test-only')))
const root = path.join(home, 'data'), file = path.join(root, 'app.db')
assert.equal(fs.realpathSync(file), file)
assert.equal(fs.realpathSync(path.join(root,'media')), path.join(root,'media'))
const DB = require('./core/server/node_modules/better-sqlite3')
const sharp = require('./core/server/node_modules/sharp')
const db = new DB(file, { fileMustExist: true, timeout: 3000 })
const idsFile = path.join(home, 'gallery-qa-ids.json')
const prefix = 'Pictelier native gallery benchmark '
async function seed() {
  assert.equal(db.prepare('SELECT COUNT(*) n FROM tasks').get().n, 1)
  const add = db.prepare(`INSERT INTO tasks (id,prompt,status,progress_percent,current_step,params_json,created_at,updated_at,finished_at,owner_kind)
    VALUES (?,?,'succeeded',100,'succeeded',?,?,?,?,'admin')`)
  const media = db.prepare(`INSERT INTO task_images (id,task_id,kind,file_path,mime_type,width,height,bytes,sha256,metadata_json,sort_order,created_at)
    VALUES (?,?,?,?,?,?,?,?,?,?,0,?)`)
  const ids = [], epoch = Date.now()+3600000
  for (const width of [3840,7680]) {
    const height = width*9/16
    // True-size textured images, not solid-color stand-ins or enlarged DTOs.
    const pixels = Buffer.alloc(width*height*3)
    let state = 1435
    for (let i=0;i<pixels.length;i+=3) {
      state = (Math.imul(state,1664525)+1013904223)>>>0
      pixels[i]=(i/39+(state>>>27))&255; pixels[i+1]=(i/(width*9)+(state>>>26))&255; pixels[i+2]=((i/75)^(state>>>25))&255
    }
    const png = await sharp(pixels,{raw:{width,height,channels:3}}).png({compressionLevel:1}).toBuffer()
    const thumb = await sharp(png).resize(720,720,{fit:'inside'}).webp({quality:90}).toBuffer()
    const files = [png,thumb].map(bytes=>({bytes, hash:createHash('sha256').update(bytes).digest('hex')}))
    const targets = []
    for (let i=0;i<144;i++) {
      const id=randomUUID(), image=randomUUID(), when=new Date(epoch-ids.length*1000).toISOString()
      const rows=[]
      for (const [j,{bytes,hash}] of files.entries()) {
        const rel = path.join(j?'thumbs':'outputs',id,j?'thumb.webp':'output.png')
        const dest = path.join(root,'media',rel)
        assert.equal(fs.realpathSync(path.dirname(path.dirname(dest))),path.dirname(path.dirname(dest)))
        fs.mkdirSync(path.dirname(dest))
        if(i) fs.linkSync(targets[j],dest)
        else { fs.writeFileSync(dest,bytes,{flag:'wx'}); targets.push(dest) }
        rows.push([j?randomUUID():image,id,j?'thumb':'output',rel,j?'image/webp':'image/png',j?720:width,j?405:height,bytes.length,hash,j?JSON.stringify({imageId:image}):null,when])
      }
      ids.push({id,when,rows,width,height})
    }
  }
  db.transaction(()=>{
    for(const {id,when,rows,width,height} of ids){
      add.run(id,prefix+id+' · '+ '多行提示词 test. '.repeat(26),JSON.stringify({n:1,size:`${width}x${height}`,quality:'high',output_format:'png'}),when,when,when)
      for(const row of rows)media.run(...row)
    }
  })()
  fs.writeFileSync(idsFile,JSON.stringify(ids.map(t=>t.id)),{flag:'wx'})
}
async function run(){
  if(process.argv[2]==='seed')return seed()
  assert.equal(process.argv[2],'finish')
  const ids=JSON.parse(fs.readFileSync(idsFile,'utf8')); assert.equal(ids.length,288)
  const remove=db.prepare('DELETE FROM tasks WHERE id=? AND prompt LIKE ?')
  db.transaction(()=>{for(const id of ids)assert.equal(remove.run(id,prefix+id+'%').changes,1)})()
}
run().catch(e=>{fs.writeFileSync(path.join(home,'gallery-error.txt'),String(e.stack));process.exitCode=1}).finally(()=>db.close())
