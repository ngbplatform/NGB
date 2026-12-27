export function inspectionPostTextFields(result: string) {
  return { result }
}

export function completeInspectionPayload(equipmentId: string, result: string) {
  return { fields: { equipment_id: equipmentId, ...inspectionPostTextFields(result) } }
}
