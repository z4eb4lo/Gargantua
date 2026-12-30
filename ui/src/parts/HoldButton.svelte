<script lang="ts">
  // Кнопка для необратимого: заполняется, пока держат. Отпустил раньше, ничего не случилось.
  import { Hold } from '../lib/hold.svelte'
  let { text, label, target, done, seconds = 1.2, disabled = false, danger = false, wide = false }: {
    text: string; label?: string; target?: unknown; done: () => void; seconds?: number; disabled?: boolean; danger?: boolean; wide?: boolean
  } = $props()
  const hold = new Hold({ seconds: (() => seconds)(), able: () => !disabled, target: () => target, done: () => done() })
</script>

<button class={{ danger, wide }} {disabled} aria-label={label ?? text} title={disabled ? undefined : 'Держите'} {@attach hold.on}>
  <i style:scale="{hold.share} 1"></i>
  <span class={{ hidden: hold.held }}>{text}</span>
  <span class={{ hidden: !hold.held }}>Держите…</span>
</button>

<style>
  button { position: relative; flex: none; overflow: hidden; display: inline-grid; place-items: center; min-height: 40px; padding: 0 20px; border-radius: 99px; font-size: 14px; white-space: nowrap; box-shadow: inset 0 0 0 1px rgb(244 239 230 / .24); touch-action: none; transition: box-shadow .25s, opacity .3s; --fill: var(--accent); }
  .danger { --fill: var(--danger); }
  .wide { width: 100%; min-height: 56px; font-size: 15px; }
  button:hover:not(:disabled) { box-shadow: inset 0 0 0 1px var(--fill); }
  button:disabled { opacity: .4; }
  i { position: absolute; inset: 0; background: color-mix(in srgb, var(--fill) 48%, transparent); transform-origin: left; }
  span { position: relative; grid-area: 1 / 1; }
  .hidden { visibility: hidden; }
</style>
