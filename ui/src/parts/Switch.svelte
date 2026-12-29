<script lang="ts">
  // Переключатель: тело на орбите. Включили, и оно загорелось.
  let { on, label, disabled = false, onflip }: { on: boolean; label: string; disabled?: boolean; onflip: () => void } = $props()
</script>

<button role="switch" aria-checked={on} aria-label={label} {disabled} onclick={onflip}><i></i></button>

<style>
  button { position: relative; width: 44px; height: 24px; flex: none; border-radius: 12px; box-shadow: inset 0 0 0 1.4px rgb(244 239 230 / .34); transition: box-shadow .3s, background .3s; }
  button::after { content: ''; position: absolute; inset: -10px -4px; } /* попасть пальцем легче, чем глазом */
  i { position: absolute; left: 6px; top: 6px; width: 12px; height: 12px; border-radius: 50%; background: rgb(244 239 230 / .62); transition: translate .42s cubic-bezier(.3, 1.5, .5, 1), background .3s, box-shadow .3s; }
  button:hover:not(:disabled) { box-shadow: inset 0 0 0 1.4px rgb(244 239 230 / .62); }
  button[aria-checked='true'] { background: color-mix(in srgb, var(--accent) 20%, transparent); box-shadow: inset 0 0 0 1.4px var(--accent); }
  button[aria-checked='true'] i { translate: 20px 0; background: var(--accent); box-shadow: 0 0 12px var(--accent); }
  button:disabled { opacity: .4; }
  button:focus-visible { border-radius: 12px; }
</style>
