import type { NotificationChannel, NotificationPreference, WorkCenterGateway } from '@ngbplatform/ui'
import type { WorkCenterGateway as SubpathGateway } from '@ngbplatform/ui/work-center'

const labels: Record<NotificationChannel, string> = { InApp: 'In-App' }

export async function loadLegacyLabels(gateway: WorkCenterGateway) {
  const custom: SubpathGateway = {
    ...gateway,
    getPreferences: async (): Promise<NotificationPreference[]> => gateway.getPreferences(),
    updatePreferences: updates => gateway.updatePreferences(updates),
  }

  const items: NotificationPreference[] = await custom.getPreferences()
  return items.map(item => {
    const channel: 'InApp' = item.channel
    return labels[channel]
  })
}
