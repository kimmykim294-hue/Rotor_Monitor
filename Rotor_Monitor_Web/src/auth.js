const STORAGE_KEY = 'rotor-monitor.auth.session'

export const auth = {
  session() {
    try { return JSON.parse(localStorage.getItem(STORAGE_KEY) || 'null') } catch { return null }
  },
  token() { return auth.session()?.token || '' },
  save(session) { localStorage.setItem(STORAGE_KEY, JSON.stringify(session)); window.dispatchEvent(new Event('rotor:auth-changed')) },
  clear() { localStorage.removeItem(STORAGE_KEY); window.dispatchEvent(new Event('rotor:auth-changed')) },
}

export function parseLogin(response, fallbackUsername) {
  const token = findString(response, ['token', 'accessToken', 'access_token', 'jwtToken'])
  if (typeof token !== 'string' || !token) throw new Error('Authentication service did not return a token.')
  return {
    token,
    username: findString(response, ['username', 'userName', 'displayName']) || fallbackUsername,
    thumbnailPhoto: findString(response, ['thumbnailPhoto', 'photo', 'avatar', 'profileImage']),
  }
}

function findString(source, names) {
  if (!source || typeof source !== 'object') return ''
  for (const [key, value] of Object.entries(source)) {
    if (names.some(name => name.toLowerCase() === key.toLowerCase()) && typeof value === 'string' && value.trim())
      return value.trim()
  }
  for (const value of Object.values(source)) {
    const found = findString(value, names)
    if (found) return found
  }
  return ''
}

export function photoUrl(value) {
  const photo = String(value || '').trim()
  if (!photo) return ''
  if (/^https?:\/\//i.test(photo) || /^data:image\/(png|jpeg|webp|gif);base64,/i.test(photo)) return photo
  if (!/^[A-Za-z0-9+/=\s]+$/.test(photo)) return ''
  return `data:image/${photo.startsWith('/9j/') ? 'jpeg' : 'png'};base64,${photo.replace(/\s/g, '')}`
}
