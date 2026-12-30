<script setup lang="ts">
import { useId } from 'vue'
import NgbDatePicker from '../primitives/NgbDatePicker.vue'

defineProps<{
  modelValue: string
  label: string
  disabled?: boolean
}>()

const emit = defineEmits<{
  'update:modelValue': [value: string]
}>()

const controlId = useId()
</script>

<template>
  <div class="min-w-0">
    <label :for="controlId" class="block text-xs font-semibold text-ngb-muted mb-1">{{ label }}</label>
    <NgbDatePicker
      :control-id="controlId"
      :model-value="modelValue"
      :disabled="disabled"
      panel-class="w-[min(100%,320px)]"
      @update:model-value="emit('update:modelValue', $event ?? '')"
    />
  </div>
</template>
