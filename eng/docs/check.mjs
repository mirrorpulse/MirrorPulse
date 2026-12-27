import { join, relative } from 'node:path'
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
            html.includes('<h1 ') &&
                html.includes(
                    'dir="' + (language === 'ar' ? 'rtl' : 'ltr') + '"',
                ),
        )
        assert(
            html.includes('public/main.js') && html.includes('public/main.css'),
        )
        assert(
            html.includes(
                'href="https://mirrorpulse.github.io/' + language + '/"',
            ),
        )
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
assert.equal(manifest.generator.name, 'DocFX')
for (const name of [
    'public/main.css',
    'public/main.js',
    'public/docfx.min.js',
    'toc.json',
    'index.json',
])
    expected.add(name)
const actual = new Set(
    entries
        .filter((e) => e.isFile())
        .map((e) =>
            relative(root, join(e.parentPath, e.name)).replaceAll('\\', '/'),
        ),
)
actual.delete('manifest.json')
for (const file of manifest.files) {
    assert(actual.delete(file.path), file.path)
    expected.delete(file.path)
    const data = read(file.path)
    assert.equal(data.length, file.bytes)
    assert.equal(
        createHash('sha256').update(data).digest('hex'),
        file.sha256.toLowerCase(),
    )
}
assert.equal(expected.size, 0)
assert.equal(actual.size, 0)
