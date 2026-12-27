import { readFileSync, readdirSync, lstatSync } from 'node:fs'
import { createHash } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import assert from 'node:assert/strict'
const root = process.argv[2]
assert(lstatSync(root).isDirectory())
const entries = readdirSync(root, { recursive: true, withFileTypes: true })
assert(entries.every((e) => e.isDirectory() || e.isFile()))
const read = (path) => readFileSync(root + '/' + path)
const manifest = JSON.parse(read('manifest.json'))
assert.equal(
    manifest.sourceCommit,
    execFileSync('git', ['rev-parse', 'HEAD'], { encoding: 'utf8' }).trim(),
)
assert.equal(manifest.contentRoot, 'mp')
const expected = new Set(['index.html', 'Sample.props'])
for (const language of ['en', 'zh', 'ar', 'fr', 'es', 'ru']) {
    for (const path of ['', 'editions/', 'engineering/']) {
        const key = language + '/' + path + 'index.html'
        expected.add(key)
        const html = read(key).toString()
        assert(
            html.includes('<h1>') &&
                html.includes(
                    'dir="' + (language === 'ar' ? 'rtl' : 'ltr') + '"',
                ),
        )
        const index = JSON.parse(
            html.match(/id="sections">([^<]+)<\/script>/)[1],
        )
        assert(index.length >= 3 && html.includes('type="search"'))
        for (const section of index) {
            const [page, anchor] = section.href.split('#')
            assert(page.startsWith('/mp/' + language + '/'))
            const target = read(page.slice(4) + 'index.html').toString()
            if (anchor)
                assert(target.includes('id="' + anchor + '"'), section.href)
        }
        for (const lang of manifest.languages)
            assert(html.includes('href="/mp/' + lang + '/' + path + '"'))
    }
}
for (const edition of ['custom', 'standard'])
    for (const page of ['welcome', 'configuration'])
        expected.add('images/' + edition + '-' + page + '.png')
for (const { version } of manifest.releases) {
    assert(/^[a-zA-Z0-9.-]+$/.test(version))
    for (const key of [...expected].filter(
        (path) => !path.startsWith('versions/'),
    ))
        expected.add('versions/' + version + '/' + key)
}
assert.equal(entries.filter((e) => e.isFile()).length, expected.size + 1)
for (const file of manifest.files) {
    assert(expected.delete(file.path))
    const data = read(file.path)
    assert.equal(data.length, file.bytes)
    assert.equal(createHash('sha256').update(data).digest('hex'), file.sha256)
}
assert.equal(expected.size, 0)
