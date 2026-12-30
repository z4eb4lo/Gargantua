<script lang="ts">
  // Ползунок с отметкой заводского значения. Сохраняет, когда отпустили, а не на каждом шаге.
  let { label, value, min, max, step = 1, home, show, onset, disabled = false }: { label: string; value: number; min: number; max: number; step?: number; home?: number; show: (v: number) => string; onset: (v: number) => void; disabled?: boolean } = $props()
  let live = $state<number | null>(null)
  const now = $derived(live ?? value)
  const at = (v: number) => max > min ? Math.min(1, Math.max(0, (v - min) / (max - min))) : 0
</script>

<label>
  <span>{label}</span><b>{show(now)}</b>
  <span class="rail" style:--at={at(now)} style:--home={home === undefined ? -1 : at(home)}>
    {#if home !== undefined}<i title="Заводское значение"></i>{/if}
    <input type="range" {min} {max} {step} {disabled} value={now} aria-valuetext={show(now)} oninput={e => { live = +e.currentTarget.value }} onchange={e => { const v = +e.currentTarget.value; live = null; if (!disabled && v !== value) onset(v) }} />
  </span>
</label>

<style>
  label { display: grid; grid-template-columns: 1fr auto; align-items: baseline; gap: 2px 16px; font-size: 14.5px; }
  b { font: 330 13px var(--mono); font-stretch: 87.5%; color: var(--paper); }
  .rail { grid-column: 1 / -1; position: relative; height: 26px; }
  .rail::before, .rail::after { content: ''; position: absolute; left: 0; top: 12px; height: 2px; border-radius: 2px; }
  .rail::before { right: 0; background: rgb(244 239 230 / .18); }
  .rail::after { width: calc(9px + (100% - 18px) * var(--at)); background: var(--accent); }
  i { position: absolute; z-index: 1; top: 8px; left: calc(9px + (100% - 18px) * var(--home)); width: 1.5px; height: 10px; background: rgb(244 239 230 / .6); }
  input { position: absolute; z-index: 2; inset: 0; width: 100%; height: 26px; margin: 0; appearance: none; background: none; cursor: pointer; }
  input:disabled { cursor: default; opacity: .5; }
  input::-webkit-slider-thumb { appearance: none; width: 18px; height: 18px; border-radius: 50%; background: var(--paper); box-shadow: 0 0 0 5px rgb(5 5 6 / .9), 0 0 18px var(--accent); transition: scale .2s; }
  input:active::-webkit-slider-thumb { scale: 1.15; }
</style>
