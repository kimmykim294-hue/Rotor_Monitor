import { useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import { auth, parseLogin } from '../auth.js'

export default function LoginPage() {
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [showPassword, setShowPassword] = useState(false)

  const submit = async event => {
    event.preventDefault()
    setBusy(true)
    setError('')
    try {
      const response = await rotorApi.login(username.trim(), password)
      const session = parseLogin(response, username.trim())
      auth.save(session)
      void connectMesSession(username.trim(), password)
    } catch (reason) {
      setError(reason.message || 'Unable to sign in.')
    } finally {
      setBusy(false)
      setPassword('')
    }
  }

  return <div className="rotor-login">
    <section className="rotor-login-visual" aria-label="Rotor Monitor">
      <div className="rotor-login-brand"><span className="rotor-login-mark" aria-hidden="true"><i/></span><span><strong>ROTOR</strong><small>TRACE HUB</small></span></div>
      <div className="rotor-login-story"><span className="rotor-login-kicker"><i/> PRODUCTION INTELLIGENCE</span><h1>Every rotation.<br/><em>In view.</em></h1><p>Machine status, production results, and traceability — together in one operational workspace.</p></div>
      <div className="rotor-login-graphic" aria-hidden="true"><span className="rotor-login-orbit orbit-one"/><span className="rotor-login-orbit orbit-two"/><span className="rotor-login-orbit orbit-three"/><span className="rotor-login-core"><i/></span><span className="rotor-login-crosshair crosshair-top"/><span className="rotor-login-crosshair crosshair-bottom"/></div>
      <div className="rotor-login-visual-foot"><span><i/> SYSTEM ACCESS</span><span>ACTIVE BALANCE M/C <b>·</b> ROTOR MONITOR</span></div>
    </section>
    <section className="rotor-login-content"><div className="rotor-login-content-inner"><div className="rotor-login-eyebrow"><span>SECURE ACCESS</span><i/></div><div className="rotor-login-card"><span className="rotor-login-step">01 / SIGN IN</span><h2>Welcome back<span>.</span></h2><p>Sign in with your factory account to continue to Rotor Monitor.</p><form onSubmit={submit}><label htmlFor="rotor-username">Username</label><input id="rotor-username" name="username" autoComplete="username" value={username} onChange={event => setUsername(event.target.value)} placeholder="Enter your username" required/><label htmlFor="rotor-password">Password</label><div className="rotor-password-field"><input id="rotor-password" name="password" type={showPassword ? 'text' : 'password'} autoComplete="current-password" value={password} onChange={event => setPassword(event.target.value)} placeholder="Enter your password" required/><button type="button" onClick={() => setShowPassword(value => !value)} aria-label={showPassword ? 'Hide password' : 'Show password'}>{showPassword ? 'Hide' : 'Show'}</button></div>{error && <p className="rotor-login-error" role="alert">{error}</p>}<button className="rotor-login-submit" disabled={busy}>{busy ? 'Signing in…' : 'Sign in'}<span aria-hidden="true">→</span></button></form><div className="rotor-login-help"><span className="rotor-login-lock" aria-hidden="true">✦</span> Access is limited to authorized factory accounts.</div></div><div className="rotor-login-content-foot">ROTOR TRACE HUB <span>© 2026</span></div></div></section>
  </div>
}

async function connectMesSession(username, password) {
  const retryDelays = [0, 5000, 15000, 30000]
  for (const delay of retryDelays) {
    if (delay) await new Promise(resolve => window.setTimeout(resolve, delay))
    const controller = new AbortController()
    const timeout = window.setTimeout(() => controller.abort(), 20000)
    try {
      await rotorApi.loginMesSession(username, password, { signal: controller.signal })
      return
    } catch (reason) {
      if (reason?.status === 401 || reason?.status === 403) return
    } finally {
      window.clearTimeout(timeout)
    }
  }
}
