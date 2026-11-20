export function installScrollRestoration(window, document) {
  window.history.scrollRestoration = 'manual'
  let restoring = false, stop = () => {}
  const save = () => {
    if (restoring) return
    const state = window.history.state || {}
    window.history.replaceState({ ...state, rotorScroll: { x: window.scrollX, y: window.scrollY } }, '')
  }
  window.addEventListener('scroll', save, { passive: true })
  const restore = () => {
    stop()
    const point = window.history.state?.rotorScroll || { x: 0, y: 0 }
    restoring = true
    let timer
    const apply = () => { if (restoring) window.scrollTo(point.x, point.y) }
    const observer = new window.ResizeObserver(apply)
    const finish = () => {
      restoring = false
      observer.disconnect()
      window.clearTimeout(timer)
      for (const event of ['wheel', 'touchstart', 'keydown', 'pointerdown']) window.removeEventListener(event, finish)
    }
    stop = finish
    for (const event of ['wheel', 'touchstart', 'keydown', 'pointerdown']) window.addEventListener(event, finish, { once: true })
    observer.observe(document.body)
    window.requestAnimationFrame(apply)
    timer = window.setTimeout(finish, 8000)
  }
  window.addEventListener('popstate', restore)
  window.addEventListener('pageshow', restore)
  window.addEventListener('rotor:navigate', () => { stop(); window.scrollTo(0, 0) })
}
