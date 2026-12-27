const root = document.documentElement
function applyTheme(value) {
    root.dataset.bsTheme =
        value ||
        (matchMedia('(prefers-color-scheme:dark)').matches ? 'dark' : 'light')
}
applyTheme()
try {
    applyTheme(localStorage.getItem('mp-theme'))
} catch {
    /* Storage is optional. */
}

addEventListener('DOMContentLoaded', () => {
    const button = document.querySelector('header button')
    button.hidden = false
    button.onclick = () => {
        applyTheme(root.dataset.bsTheme === 'dark' ? 'light' : 'dark')
        try {
            localStorage.setItem('mp-theme', root.dataset.bsTheme)
        } catch {
            /* Session only. */
        }
    }
    const menus = document.querySelectorAll('details')
    function closeMenus(event) {
        for (const menu of menus) {
            if (!menu.open || (event && menu.contains(event.target))) continue
            menu.open = false
            if (!event) menu.querySelector('summary').focus()
        }
    }
    document.addEventListener('click', closeMenus)
    const input = document.querySelector('input')
    const results = input.nextElementSibling
    const sections = JSON.parse(document.getElementById('sections').textContent)
    input.parentElement.hidden = false
    input.oninput = () => {
        const query = input.value.trim().toLowerCase()
        results.replaceChildren()
        if (!query) return
        for (const { text, title, href } of sections) {
            if (!text.toLowerCase().includes(query)) continue
            const link = document.createElement('a')
            link.href = href
            link.textContent = title
            results.append(link)
        }
        if (!results.childElementCount)
            results.textContent = results.dataset.empty
    }
    document.addEventListener('keydown', (event) => {
        if (event.key === 'Escape') {
            closeMenus()
            input.value = ''
            results.replaceChildren()
        }
    })
})
