import { marked } from 'marked'
import { execFileSync } from 'node:child_process'
import { readFileSync, mkdirSync, writeFileSync, existsSync } from 'node:fs'
import { createHash } from 'node:crypto'
import { dirname } from 'node:path'

const sourceCommit = execFileSync('git',['rev-parse','HEAD'],{encoding:'utf8'}).trim()
const languages = {
  en:['en-US','English','Next preview','Quick start','Custom edition','Engineering'],
  zh:['zh-CN','中文','下一预览版','快速入门','定制版','工程指南'],
  ar:['ar-SA','العربية','المعاينة القادمة','بدء الاستخدام','نسخة مخصصة','دليل المطور'],
  es:['es-ES','Español','Próxima vista previa','Inicio rápido','Edición personalizada','Ingeniería'],
  fr:['fr-FR','Français','Prochaine préversion','Démarrage','Édition personnalisée','Guide technique'],
  ru:['ru-RU','Русский','Следующая пробная версия','Начало работы','Собственная сборка','Разработка']
}
const out = process.argv[2] || 'artifacts/docs/mp'
if (existsSync(out)) throw Error('Choose a fresh output directory')
const files = []
function emit(path, data) {
  const dest = out+'/'+path
  mkdirSync(dirname(dest),{recursive:true})
  writeFileSync(dest,data)
  files.push({path, bytes: Buffer.byteLength(data), sha256:createHash('sha256').update(data).digest('hex')})
}
const styles = readFileSync('eng/docs/help.css','utf8').replaceAll('\r','')
const pages = ['', 'editions/', 'engineering/']
const link = (url,label)=>'<a href="'+url+'">'+label+'</a>'
// Append reviewed release tags here only after publication. Rebuild from immutable Git objects.
const releases = JSON.parse(readFileSync('eng/docs/releases.json'))
const seen = new Set()
for (const {version,commit} of releases) {
  if (!/^\d+\.\d+\.\d+(?:[.-][a-zA-Z0-9]+)*$/.test(version) || seen.has(version) ||
      !/^[0-9a-f]{40}$/.test(commit) ||
      execFileSync('git',['rev-parse','v'+version+'^{commit}'],{encoding:'utf8'}).trim()!==commit) throw Error('Invalid release record')
  seen.add(version)
}
for (const release of [null,...releases]) {
const base = release ? 'versions/'+release.version+'/' : ''
const revision = release?.commit ?? sourceCommit
const doc = path => release ? execFileSync('git',['show',revision+':docs/'+path],{maxBuffer:10000000}) : readFileSync('docs/'+path)
for (const [lang,[tag,,version,...titles]] of Object.entries(languages)) {
  for (const [i,page] of pages.entries()) {
    const file = ['help/'+tag,'editions/'+tag,'editions/'+tag+'-engineering'][i]
    const source = doc(file+'.md').toString().replaceAll('\r','')
      .replace(/^\[English\].*$/m,'')
      .replaceAll('](../windows-support.md)','](/'+lang+'/download/)')
      .replaceAll('](../cli.md)','](https://github.com/mirrorpulse/MirrorPulse/blob/'+revision+'/docs/cli.md)')
      .replaceAll('](images/','](/mp/images/').replaceAll('](Sample.props)','](/mp/Sample.props)')
      .replace(/\]\(([a-z]{2}-[A-Z]{2})(-engineering)?\.md\)/g,(_,locale,advanced)=>{
        const [key] = Object.entries(languages).find(([,v])=>v[0]===locale)
        return '](/mp/'+key+'/'+pages[advanced?2:1]+')'
      })
    const body = marked.parse(source,{renderer:Object.assign(new marked.Renderer(),{
      html(){throw Error('Raw HTML in '+file)}
    })}).replaceAll('<img ','<img loading="lazy" ')
    if (/href="(?!https:\/\/|\/[^/]|#)/.test(body)) throw Error(file+' unexpected link')
    const switches = Object.entries(languages).map(([key,[,name]])=>link('/mp/'+key+'/'+page,name)).join(' ')
    const nav = titles.map((title,n)=>link('/mp/'+lang+'/'+pages[n],title)).join(' ')
    const choices = [link('/mp/'+lang+'/'+page,version),...releases.map(v=>link('/mp/versions/'+v.version+'/'+lang+'/'+page,'v'+v.version))].join(' ')
    const html = '<!doctype html><html lang="'+tag+'" dir="'+(lang==='ar'?'rtl':'ltr')+'"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>'+titles[i]+' · MirrorPulse</title><link rel="canonical" href="https://mirrorpulse.github.io/mp/'+lang+'/'+page+'"><style>'+styles+'</style><header>'+link('/'+lang+'/','MirrorPulse')+' · '+(release?'v'+release.version:version)+' <bdi>'+revision.slice(0,8)+'</bdi><div>'+choices+'</div><div>'+switches+'</div></header><nav>'+nav+'</nav><main>'+body+'</main></html>'
    const rendered = html.replaceAll('/mp/', '/mp/'+base).replace(choices.replaceAll('/mp/', '/mp/'+base), choices)
    emit(base+lang+'/'+page+'index.html',rendered)
    if (!i && lang==='en') emit(base+'index.html',rendered)
  }
}
for (const edition of ['standard','custom']) for (const view of ['configuration','welcome']) {
  const name = 'images/'+edition+'-'+view+'.png'
  emit(base+name,doc('editions/'+name))
}
emit(base+'Sample.props',doc('editions/Sample.props').toString().replaceAll('\r',''))
}
emit('manifest.json',JSON.stringify({schemaVersion:1,project:'MirrorPulse',sourceRepository:'mirrorpulse/MirrorPulse',sourceCommit,version:'next',releases,languages:Object.keys(languages),contentRoot:'mp',files},null,2)+'\n')
