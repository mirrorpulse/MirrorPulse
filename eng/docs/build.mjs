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
for (const [lang,[tag,,version,...titles]] of Object.entries(languages)) {
  for (const [i,page] of pages.entries()) {
    const file = ['help/'+tag,'editions/'+tag,'editions/'+tag+'-engineering'][i]
    const source = readFileSync('docs/'+file+'.md','utf8').replaceAll('\r','')
      .replace(/^\[English\].*$/m,'')
      .replaceAll('](../windows-support.md)','](/'+lang+'/download/)')
      .replaceAll('](../cli.md)','](https://github.com/mirrorpulse/MirrorPulse/blob/'+sourceCommit+'/docs/cli.md)')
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
    const html = '<!doctype html><html lang="'+tag+'" dir="'+(lang==='ar'?'rtl':'ltr')+'"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>'+titles[i]+' · MirrorPulse</title><link rel="canonical" href="https://mirrorpulse.github.io/mp/'+lang+'/'+page+'"><style>'+styles+'</style><header>'+link('/'+lang+'/','MirrorPulse')+' · '+version+' <bdi>'+sourceCommit.slice(0,8)+'</bdi><div>'+switches+'</div></header><nav>'+nav+'</nav><main>'+body+'</main></html>'
    emit(lang+'/'+page+'index.html',html)
    if (!i && lang==='en') emit('index.html',html)
  }
}
for (const edition of ['standard','custom']) for (const view of ['configuration','welcome']) {
  const name = 'images/'+edition+'-'+view+'.png'
  emit(name,readFileSync('docs/editions/'+name))
}
emit('Sample.props',readFileSync('docs/editions/Sample.props','utf8').replaceAll('\r',''))
emit('manifest.json',JSON.stringify({schemaVersion:1,project:'MirrorPulse',sourceRepository:'mirrorpulse/MirrorPulse',sourceCommit,version:'next',languages:Object.keys(languages),contentRoot:'mp',files},null,2)+'\n')
