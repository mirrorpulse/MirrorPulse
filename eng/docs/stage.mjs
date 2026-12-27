import { execFileSync } from 'node:child_process'
import { readFileSync, mkdirSync, writeFileSync, existsSync } from 'node:fs'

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

const out = 'artifacts/docs/workspace'
if (existsSync(out)) throw Error('Use a fresh staging directory')
function emit(path, data) {
    const dest = out + '/' + path
    mkdirSync(dirname(dest), { recursive: true })
    writeFileSync(dest, data)
}
const toc = []
const pages = ['', 'editions/', 'engineering/']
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
        const group = {
            name: languages[lang][1] + (release ? ' ' + release.version : ''),
            items: [],
        }
        toc.push(group)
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

            const entry = base + lang + '/' + page + 'index.md'
            group.items.push({ name: titles[i], href: entry })
            const versions = [{ version: null }, ...releases]
                .map(
                    ({ version: v }) =>
                        '[' +
                        (v ? 'v' + v : version) +
                        '](/mp/' +
                        (v ? 'versions/' + v + '/' : '') +
                        lang +
                        '/' +
                        page +
                        ')',
                )
                .join(' · ')
            const choices = Object.entries(languages)
                .map(
                    ([key, [, name]]) =>
                        '[' + name + '](/mp/' + base + key + '/' + page + ')',
                )
                .join(' · ')
            const content = source
                .replaceAll('/mp/', '/mp/' + base)
                .replace(
                    /^(# .+)$/m,
                    '$1\n\n' + versions + ' · ' + choices + '\n',
                )
            emit(entry, content)
            if (!i && lang === 'en') emit(base + 'index.md', content)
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

emit('toc.yml', JSON.stringify(toc))
