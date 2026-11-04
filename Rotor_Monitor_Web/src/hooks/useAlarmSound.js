import { useEffect, useRef } from 'react'

const alarmStatuses = new Set(['ALARM', 'ERROR'])

function playAlarm(context) {
  const start = context.currentTime + 0.02
  const beepCount = 5

  Array.from({ length: beepCount }).forEach((_, index) => {
    const oscillator = context.createOscillator()
    const gain = context.createGain()
    const noteStart = start + index * 0.18
    oscillator.type = 'square'
    oscillator.frequency.value = 980
    gain.gain.setValueAtTime(0.0001, noteStart)
    gain.gain.exponentialRampToValueAtTime(0.22, noteStart + 0.008)
    gain.gain.setValueAtTime(0.22, noteStart + 0.095)
    gain.gain.exponentialRampToValueAtTime(0.0001, noteStart + 0.12)
    oscillator.connect(gain).connect(context.destination)
    oscillator.start(noteStart)
    oscillator.stop(noteStart + 0.13)
  })
}

function playCalculate(context) {
  const start = context.currentTime + 0.02

  ;[0, 0.24, 0.48].forEach((offset, index) => {
    const oscillator = context.createOscillator()
    const gain = context.createGain()
    const noteStart = start + offset
    oscillator.type = 'sine'
    oscillator.frequency.value = index === 1 ? 620 : 700
    gain.gain.setValueAtTime(0.0001, noteStart)
    gain.gain.exponentialRampToValueAtTime(0.075, noteStart + 0.015)
    gain.gain.exponentialRampToValueAtTime(0.0001, noteStart + 0.15)
    oscillator.connect(gain).connect(context.destination)
    oscillator.start(noteStart)
    oscillator.stop(noteStart + 0.17)
  })
}

export function useAlarmSound(machineStates, processType, calculateEnabled = false) {
  const contextRef = useRef(null)
  const previousStatuses = useRef({})
  const pendingSound = useRef(null)
  const calculateEnabledRef = useRef(calculateEnabled)

  useEffect(() => {
    calculateEnabledRef.current = calculateEnabled
  }, [calculateEnabled])

  useEffect(() => {
    const unlockAudio = async () => {
      const AudioContext = window.AudioContext || window.webkitAudioContext
      if (!AudioContext) return
      contextRef.current ??= new AudioContext()
      if (contextRef.current.state === 'suspended') await contextRef.current.resume()
      if (pendingSound.current && contextRef.current.state === 'running') {
        const sound = pendingSound.current
        pendingSound.current = null
        if (sound === 'alarm') playAlarm(contextRef.current)
        else if (sound === 'calculate' && calculateEnabledRef.current) playCalculate(contextRef.current)
      }
    }

    window.addEventListener('pointerdown', unlockAudio, { passive: true })
    window.addEventListener('keydown', unlockAudio)
    return () => {
      window.removeEventListener('pointerdown', unlockAudio)
      window.removeEventListener('keydown', unlockAudio)
      contextRef.current?.close()
      contextRef.current = null
    }
  }, [])

  useEffect(() => {
    if (!calculateEnabled && pendingSound.current === 'calculate') pendingSound.current = null
  }, [calculateEnabled])

  useEffect(() => {
    let sound = null
    const nextStatuses = { ...previousStatuses.current }

    Object.values(machineStates).forEach(state => {
      if (!state?.machineId) return
      const status = String(state.status || '').toUpperCase()
      const previous = previousStatuses.current[state.machineId]
      nextStatuses[state.machineId] = status
      if (state.processType !== processType) return
      if (alarmStatuses.has(status) && !alarmStatuses.has(previous)) sound = 'alarm'
      else if (!sound && calculateEnabled && status === 'CALCULATE' && previous !== 'CALCULATE')
        sound = 'calculate'
    })
    previousStatuses.current = nextStatuses
    if (!sound) return

    const context = contextRef.current
    if (context?.state === 'running') {
      if (sound === 'alarm') playAlarm(context)
      else playCalculate(context)
    } else {
      // An alarm always takes priority if both statuses arrive before audio is unlocked.
      if (sound === 'alarm' || !pendingSound.current) pendingSound.current = sound
    }
  }, [machineStates, processType, calculateEnabled])
}
