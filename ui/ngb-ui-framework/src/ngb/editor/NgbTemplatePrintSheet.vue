<script setup lang="ts">
import { computed, type CSSProperties } from 'vue';
import type { PrintSheet } from './documentPrint';

const props = defineProps<{ sheet: PrintSheet; title: string }>();

const styles = computed<CSSProperties[]>(() => props.sheet.styles.map(style => {
  const border = '1px solid currentColor';
  return {
    fontFamily: style.font,
    fontSize: style.size + 'pt',
    fontWeight: style.bold ? 'bold' : 'normal',
    fontStyle: style.italic ? 'italic' : 'normal',
    color: style.color ?? undefined,
    backgroundColor: style.fill ?? undefined,
    textAlign: style.alignment === 'general' ? undefined : style.alignment,
    whiteSpace: style.wrap ? 'pre-wrap' : 'pre',
    borderTop: style.topBorder ? border : undefined,
    borderRight: style.rightBorder ? border : undefined,
    borderBottom: style.bottomBorder ? border : undefined,
    borderLeft: style.leftBorder ? border : undefined,
  };
}));

const columns = computed(() => {
  const total = props.sheet.widths.reduce((sum, width) => sum + width, 0);
  return props.sheet.widths.map(width => 100 * width / total + '%');
});

const pageRule = computed(() => {
  const page = props.sheet.page;
  const size = page.paper === 'A4' ? 'A4' : 'letter';
  const orientation = page.orientation === 'landscape' ? 'landscape' : 'portrait';
  const margins = [page.top, page.right, page.bottom, page.left].map(value => Number(value) + 'in').join(' ');
  return '@page { size: ' + size + ' ' + orientation + '; margin: ' + margins + '; }';
});
</script>

<template>
  <article class="document-print-sheet template-sheet" :aria-label="title">
    <Teleport to="head">
      <component :is="'style'" v-text="pageRule" />
    </Teleport>
    <table v-for="(section, index) in sheet.sections" :key="index">
      <colgroup>
        <col v-for="(width, column) in columns" :key="column" :style="{ width }">
      </colgroup>
      <component
        :is="group.tag"
        v-for="group in [{ tag: 'thead', rows: section.header }, { tag: 'tbody', rows: section.rows }]"
        :key="group.tag"
      >
        <tr v-for="(row, r) in group.rows" :key="r" :style="{ height: row.height + 'pt' }">
          <component
            :is="group.tag === 'thead' ? 'th' : 'td'"
            v-for="(cell, c) in row.cells"
            :key="c"
            :scope="group.tag === 'thead' ? 'col' : undefined"
            :style="styles[cell.style]"
            :colspan="cell.columnSpan"
            :rowspan="cell.rowSpan"
          >
            <img v-if="cell.image" :src="cell.image.source" :alt="cell.image.description"
              :width="cell.image.width" :height="cell.image.height">
            <template v-else>{{ cell.text }}</template>
          </component>
        </tr>
      </component>
    </table>
  </article>
</template>

<style scoped>
.template-sheet table {
  width: 100%;
  table-layout: fixed;
  border-collapse: collapse;
}

.template-sheet img {
  display: block;
  max-width: 100%;
  height: auto;
}

.template-sheet th,
.template-sheet td {
  padding: 0 4pt;
  overflow-wrap: anywhere;
  vertical-align: middle;
}

@media print {
  .template-sheet {
    print-color-adjust: exact;
  }

  .template-sheet thead {
    display: table-header-group;
  }

  .template-sheet tr {
    break-inside: avoid;
  }
}
</style>
