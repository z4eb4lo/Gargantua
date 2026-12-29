<script lang="ts">
  // Имя собрано из одной линии. Кольцо буквы Ю светится: это фотонное кольцо дыры.
  let { height = 15 }: { height?: number } = $props()
  const G = 'M0 20V0h11', L = 'M0 20 7.6 0l7.6 20', R = 'M0 20V0h5.6a5.7 5.7 0 0 1 0 11.4H0', N = 'M0 0v20M13 0v20M0 10h13', T = 'M0 0h14M7 0v20'
  const letters: [number, string][] = [[0, G], [16, L], [38, R], [56, G], [72, L], [95, N], [115, T], [167, L]]
</script>

<svg {height} viewBox="-1.5 -2.5 187 25" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" role="img" aria-label="Гаргантюа">
  {#each letters as [x, d], i}<path {d} transform="translate({x})" style:--i={i} />{/each}
  <path d="M136 0v20M136 10h5.6" style:--i={7} />
  <circle class="glow" cx="151.6" cy="10" r="10" />
  <circle class="ring" cx="151.6" cy="10" r="10" />
</svg>

<style>
  svg { display: block; overflow: visible; }
  path { animation: write 1.1s var(--ease) backwards; animation-delay: calc(.35s + var(--i) * .07s); }
  .ring { stroke: var(--accent); stroke-width: 2.1; animation: write 1s ease .2s backwards; }
  .glow { stroke: var(--accent); stroke-width: 5; opacity: .5; filter: blur(3.2px); animation: write 1.6s ease .2s backwards; }
  @keyframes write { from { opacity: 0; } }
</style>
