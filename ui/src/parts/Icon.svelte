<script lang="ts">
  const PATHS = {
    motion: 'M2 6h4M1 10h3M2 14h4M18 10a5.5 5.5 0 1 1-11 0 5.5 5.5 0 0 1 11 0Z', still: 'M18 10a8 8 0 1 1-16 0 8 8 0 0 1 16 0ZM8 7v6m4-6v6',
    min: 'M5 10h10', max: 'M5.5 5.5h9v9h-9z', restore: 'M5.5 7.5h7v7h-7zM8 7.5V5.5h6.5V12h-2', close: 'M5.5 5.5l9 9M14.5 5.5l-9 9',
    sound: 'M4 8v4h2.6L10 15V5L6.6 8zM12.6 7.6a3.4 3.4 0 0 1 0 4.8M14.8 5.4a6.5 6.5 0 0 1 0 9.2', mute: 'M4 8v4h2.6L10 15V5L6.6 8zM13 8l4 4M17 8l-4 4',
    arrow: 'M4 10h11.5M11 5.5l4.5 4.5-4.5 4.5', folder: 'M3 6.2c0-.7.5-1.2 1.2-1.2h3.4l1.6 1.8h6.6c.7 0 1.2.5 1.2 1.2v6c0 .7-.5 1.2-1.2 1.2H4.2c-.7 0-1.2-.5-1.2-1.2z',
    check: 'M4.5 10.5l3.8 3.8 7.4-8.4', undo: 'M7.5 5L4 8.5 7.5 12M4.4 8.5h7.2a4 4 0 0 1 0 8H8', chevron: 'M6 8l4 4 4-4', stop: 'M6 6h8v8H6z', bin: 'M4 6h12M8 6V4.4h4V6M5.6 6l.7 9.6h7.4l.7-9.6',
  }
  let { name, size = 20 }: { name: keyof typeof PATHS; size?: number } = $props()
</script>

<svg width={size} height={size} viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.35" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d={PATHS[name]} /></svg>

<style>svg { flex: none; display: block; }</style>
