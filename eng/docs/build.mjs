import { marked } from 'marked'
import { execFileSync } from 'node:child_process'
import { readFileSync, mkdirSync, writeFileSync, existsSync } from 'node:fs'
import { createHash } from 'node:crypto'
import { dirname } from 'node:path'

const sourceCommit = execFileSync('git', ['rev-parse', 'HEAD'], {
    encoding: 'utf8',
}).trim()
const languages = {
    en: [
        'en-US',
        'English',
        'Next preview',
        'Quick start',
        'Custom edition',
        'Engineering',
    ],
    zh: ['zh-CN', '中文', '下一预览版', '快速入门', '定制版', '工程指南'],
    ar: [
        'ar-SA',
        'العربية',
        'المعاينة القادمة',
        'بدء الاستخدام',
        'نسخة مخصصة',
        'دليل المطور',
    ],
    es: [
        'es-ES',
        'Español',
        'Próxima vista previa',
        'Inicio rápido',
        'Edición personalizada',
        'Ingeniería',
    ],
    fr: [
        'fr-FR',
        'Français',
        'Prochaine préversion',
        'Démarrage',
        'Édition personnalisée',
        'Guide technique',
    ],
    ru: [
        'ru-RU',
        'Русский',
        'Следующая пробная версия',
        'Начало работы',
        'Собственная сборка',
        'Разработка',
    ],
}
const out = process.argv[2] || 'artifacts/docs/mp'
if (existsSync(out)) throw Error('Choose a fresh output directory')
const files = []
function emit(path, data) {
    const dest = out + '/' + path
    mkdirSync(dirname(dest), { recursive: true })
    writeFileSync(dest, data)
    files.push({
        path,
        bytes: Buffer.byteLength(data),
        sha256: createHash('sha256').update(data).digest('hex'),
    })
}
const styles = (
    readFileSync('eng/docs/help.css', 'utf8') +
    readFileSync('eng/docs/layout.css', 'utf8')
).replaceAll('\r', '')
const script = readFileSync('eng/docs/help.js', 'utf8').replaceAll('\r', '')
const ui = {
    en: ['Search help', 'On this page', 'Theme', 'No matches'],
    zh: ['搜索帮助', '本页内容', '主题', '无匹配结果'],
    ar: ['ابحث في المساعدة', 'في هذه الصفحة', 'المظهر', 'لا توجد نتائج'],
    fr: ['Rechercher dans l’aide', 'Sur cette page', 'Thème', 'Aucun résultat'],
    es: ['Buscar en la ayuda', 'En esta página', 'Tema', 'Sin resultados'],
    ru: ['Поиск по справке', 'На этой странице', 'Тема', 'Нет совпадений'],
}

const pages = ['', 'editions/', 'engineering/']
const link = (url, label) => '<a href="' + url + '">' + label + '</a>'
// Append reviewed release tags here only after publication. Rebuild from immutable Git objects.
const releases = JSON.parse(readFileSync('eng/docs/releases.json'))
const seen = new Set()
for (const { version, commit } of releases) {
    if (
        !/^\d+\.\d+\.\d+(?:[.-][a-zA-Z0-9]+)*$/.test(version) ||
        seen.has(version) ||
        !/^[0-9a-f]{40}$/.test(commit) ||
        execFileSync('git', ['rev-parse', 'v' + version + '^{commit}'], {
            encoding: 'utf8',
        }).trim() !== commit
    )
        throw Error('Invalid release record')
    seen.add(version)
}
for (const release of [null, ...releases]) {
    const base = release ? 'versions/' + release.version + '/' : ''
    const revision = release?.commit ?? sourceCommit
    const doc = (path) =>
        release
            ? execFileSync('git', ['show', revision + ':docs/' + path], {
                  maxBuffer: 10000000,
              })
            : readFileSync('docs/' + path)
    for (const [lang, [tag, , version, ...titles]] of Object.entries(
        languages,
    )) {
        const articles = []
        const index = []
        for (const [i, page] of pages.entries()) {
            const file = [
                'help/' + tag,
                'editions/' + tag,
                'editions/' + tag + '-engineering',
            ][i]
            const source = doc(file + '.md')
                .toString()
                .replaceAll('\r', '')
                .replace(/^\[English\].*$/m, '')
                .replaceAll(
                    '](../windows-support.md)',
                    '](/' + lang + '/download/)',
                )
                .replaceAll(
                    '](../cli.md)',
                    '](https://github.com/mirrorpulse/MirrorPulse/blob/' +
                        revision +
                        '/docs/cli.md)',
                )
                .replaceAll('](images/', '](/mp/images/')
                .replaceAll('](Sample.props)', '](/mp/Sample.props)')
                .replace(
                    /\]\(([a-z]{2}-[A-Z]{2})(-engineering)?\.md\)/g,
                    (_, locale, advanced) => {
                        const [key] = Object.entries(languages).find(
                            ([, v]) => v[0] === locale,
                        )
                        return (
                            '](/mp/' + key + '/' + pages[advanced ? 2 : 1] + ')'
                        )
                    },
                )
            let body = marked
                .parse(source, {
                    renderer: Object.assign(new marked.Renderer(), {
                        html() {
                            throw Error('Raw HTML in ' + file)
                        },
                    }),
                })
                .replaceAll('<img ', '<img loading="lazy" ')
            if (/href="(?!https:\/\/|\/[^/]|#)/.test(body))
                throw Error(file + ' unexpected link')
            const outline = []
            const anchors = new Set()
            body = body.replace(/<h([23])>(.*?)<\/h\1>/g, (_, level, label) => {
                const title = label.replace(/<[^>]*>/g, '')
                const slug =
                    title
                        .toLowerCase()
                        .replace(/[^\p{L}\p{N}]+/gu, '-')
                        .replace(/^-|-$/g, '') || 'section'
                let id = slug
                for (let n = 2; anchors.has(id); n++) id = slug + '-' + n
                anchors.add(id)
                outline.push(link('#' + id, title))
                return (
                    '<h' +
                    level +
                    ' id="' +
                    id +
                    '">' +
                    label +
                    '</h' +
                    level +
                    '>'
                )
            })
            const href = '/mp/' + base + lang + '/' + page
            for (const section of body.split(/(?=<h[23] )/)) {
                const id = section.match(/^<h[23] id="([^"]+)"/)?.[1]
                const title =
                    section.match(/^<h[23] [^>]+>(.*?)<\/h/)?.[1] || titles[i]
                const text = section
                    .replace(/<[^>]*>/g, ' ')
                    .replace(/\s+/g, ' ')
                    .trim()
                index.push({
                    href: href + (id ? '#' + id : ''),
                    title: title.replace(/<[^>]*>/g, ''),
                    text,
                })
            }
            articles.push({ page, body, outline })
        }
        for (const [i, { page, body, outline }] of articles.entries()) {
            const [search, contents, theme, empty] = ui[lang]
            const switches = Object.entries(languages)
                .map(([key, [, name]]) =>
                    link('/mp/' + base + key + '/' + page, name),
                )
                .join(' ')
            const nav = titles
                .map(
                    (title, n) =>
                        '<li>' +
                        link('/mp/' + base + lang + '/' + pages[n], title) +
                        '</li>',
                )
                .join('')
            const choices = [
                link('/mp/' + lang + '/' + page, version),
                ...releases.map((v) =>
                    link(
                        '/mp/versions/' + v.version + '/' + lang + '/' + page,
                        'v' + v.version,
                    ),
                ),
            ].join(' ')
            const html = `<!doctype html>
<html lang="${tag}" dir="${lang === 'ar' ? 'rtl' : 'ltr'}" data-bs-theme="light">
<head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>${titles[i]} · MirrorPulse</title>
<link rel="canonical" href="https://mirrorpulse.github.io/mp/${base + lang}/${page}">
<style>${styles}</style><script>${script}</script></head>
<body><header class="bg-body"><nav class="navbar">
<a class="navbar-brand" href="/${lang}/">← MirrorPulse</a>
<details><summary>${release ? 'v' + release.version : version}</summary><div>${choices}</div></details>
<details><summary>${languages[lang][1]}</summary><div>${switches}</div></details>
<a href="https://github.com/mirrorpulse/MirrorPulse">GitHub</a>
<button hidden aria-label="${theme}">◐</button>
</nav></header>
<main class="container-xxl">
<div class="rail"><div class="sidefilter" hidden>
<input type="search" class="form-control" placeholder="${search}" aria-label="${search}">
<div role="status" data-empty="${empty}"></div></div>
<nav class="sidetoc toc"><ul class="nav">${nav}</ul></nav></div>
<article>${body.replaceAll('/mp/', '/mp/' + base)}</article>
<aside class="affix"><strong>${contents}</strong>${outline.join('')}</aside></main>
<footer class="border-top">MirrorPulse Team · <bdi>${revision.slice(0, 8)}</bdi></footer>
<script type="application/json" id="sections">${JSON.stringify(index).replaceAll('<', '\\u003c')}</script></body></html>`
            emit(base + lang + '/' + page + 'index.html', html)
            if (!i && lang === 'en') emit(base + 'index.html', html)
        }
    }
    for (const edition of ['standard', 'custom'])
        for (const view of ['configuration', 'welcome']) {
            const name = 'images/' + edition + '-' + view + '.png'
            emit(base + name, doc('editions/' + name))
        }
    emit(
        base + 'Sample.props',
        doc('editions/Sample.props').toString().replaceAll('\r', ''),
    )
}
emit(
    'manifest.json',
    JSON.stringify(
        {
            schemaVersion: 1,
            project: 'MirrorPulse',
            sourceRepository: 'mirrorpulse/MirrorPulse',
            sourceCommit,
            version: 'next',
            releases,
            languages: Object.keys(languages),
            contentRoot: 'mp',
            files,
        },
        null,
        2,
    ) + '\n',
)
