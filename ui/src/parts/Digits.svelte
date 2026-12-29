<script lang="ts">
  // Цифры в ячейках одной ширины: число на бегу не дёргает строку.
  let { value }: { value: string } = $props()
  const chars = $derived([...value])
</script>

<span class="digits" aria-label={value}>{#each chars as c, i (chars.length - i)}<span aria-hidden="true" class={{ cell: c >= '0' && c <= '9' }}>{c}</span>{/each}</span>

<style>
  .digits { white-space: nowrap; }
  .cell { display: inline-block; width: .615em; text-align: center; }
</style>
