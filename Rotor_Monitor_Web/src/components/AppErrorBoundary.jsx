import { Component } from 'react'

export class AppErrorBoundary extends Component {
  state = { error: null }

  static getDerivedStateFromError(error) {
    return { error }
  }

  componentDidCatch(error, details) {
    console.error('Rotor Monitor render failed', error, details)
  }

  render() {
    if (!this.state.error) return this.props.children
    return <main className="app-fatal-error" role="alert">
      <section>
        <h1>Unable to display this page</h1>
        <p>The page received data it could not display. Reload after the frontend and API have both been restarted.</p>
        <details><summary>Technical details</summary><pre>{String(this.state.error?.message || this.state.error)}</pre></details>
        <button type="button" onClick={() => window.location.reload()}>Reload page</button>
      </section>
    </main>
  }
}
