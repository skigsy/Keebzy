const film = document.querySelector('video')
const sound = document.querySelector('#sound')
const copy = document.querySelector('#copy')
const send = document.querySelector('#send')
const stopAll = document.querySelector('#stop')
const message = document.querySelector('#status')

function updateSound() {
  sound.textContent = film.paused || film.muted || !film.volume ? 'Play with sound' : 'Mute'
}
for (const event of ['play', 'pause', 'volumechange']) film.addEventListener(event, updateSound)
sound.hidden = false
sound.onclick = () => {
  if (!film.paused && !film.muted && film.volume) {
    film.muted = true
    return
  }
  if (film.muted || !film.volume) film.currentTime = 0
  if (!film.volume) film.volume = 0.5
  film.muted = false
  film.play().catch(updateSound)
}
if (!matchMedia('(prefers-reduced-motion: reduce)').matches && !/^#(try|install)$/.test(location.hash)) {
  film.muted = true
  film.play().catch(updateSound)
}
new IntersectionObserver(([entry]) => {
  if (!entry.isIntersecting) film.pause()
}).observe(film)

const stages = {
  ready: {
    codex: 'Ready', tab: 'No tab', action: 'Send Codex to Tab 1',
    text: 'Claude is using Tab 1. Send Codex there to see what happens.',
    next: 'blocked'
  },
  blocked: {
    codex: 'Click blocked', tab: 'Tab 1', action: 'Give Codex a new tab',
    text: 'Tab 1 is busy. Keebzy blocks the second click before it reaches the invoice.',
    next: 'parallel'
  },
  parallel: {
    codex: 'Checking totals', tab: 'Tab 2', action: 'Try again',
    text: 'Both agents can work at once on separate tabs. Try Stop all or press Esc.',
    next: 'ready'
  }
}
let stage = 'ready'
let stopped = false
function render() {
  const step = stages[stage]
  document.querySelector('#claude').textContent = stopped ? 'Stopped' : 'Reading invoice'
  document.querySelector('#codex').textContent = stopped ? 'Stopped' : step.codex
  document.querySelector('#target').textContent = step.tab
  stopAll.textContent = stopped ? 'Enable new work' : 'Stop all'
  stopAll.classList.toggle('stopped', stopped)
  send.textContent = stopped ? 'Try a click while stopped' : step.action
  message.textContent = stopped ? 'New actions are blocked. An action already sent may finish.' : step.text
}
stopAll.onclick = () => {
  if (stopped) stage = 'ready'
  stopped = !stopped
  render()
}
send.onclick = () => {
  if (stopped) {
    message.textContent = 'Click blocked. Enable new work to start fresh. Nothing gets replayed.'
    return
  }
  stage = stages[stage].next
  render()
}
const demo = document.querySelector('.sim')
demo.hidden = false
document.documentElement.classList.add('ready')
document.addEventListener('keydown', event => {
  if (event.key !== 'Escape' || stopped || document.fullscreenElement) return
  const rect = demo.getBoundingClientRect()
  if (rect.bottom > 0 && rect.top < innerHeight) {
    stopped = true
    render()
  }
})

copy.hidden = false
copy.onclick = async () => {
  const prompt = document.querySelector('#prompt')
  try {
    await navigator.clipboard.writeText(prompt.textContent)
    copy.textContent = 'Copied ✓'
  } catch {
    prompt.closest('details').open = true
    document.getSelection().selectAllChildren(prompt)
    copy.textContent = 'Select and copy below'
  }
}
