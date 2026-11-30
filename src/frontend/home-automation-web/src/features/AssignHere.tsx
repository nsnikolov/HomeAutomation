import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Button } from '../shared/ui'

/**
 * Assigns a provider device that belongs to no property to this property, without a room.
 * Rooms are optional and are changed from the device's menu on the Devices page.
 */
const englishTexts = { idle: 'Assign here', pending: 'Assigning…', error: 'Could not assign this device.' }

export function AssignHere({ property, assign, texts = englishTexts, className = 'filters' }: {
  property: number; assign: () => Promise<unknown>; texts?: typeof englishTexts; className?: string
}) {
  const client = useQueryClient()
  const assignment = useMutation({
    mutationFn: assign,
    onSuccess: () => Promise.all([client.invalidateQueries({ queryKey: ['property', property] }),
      client.invalidateQueries({ queryKey: ['property-management'] })]),
  })
  return <div className={className}>
    <Button variant="outline" disabled={assignment.isPending} onClick={() => assignment.mutate()}>
      {assignment.isPending ? texts.pending : texts.idle}
    </Button>
    {assignment.isError && <p role="alert">{texts.error}</p>}
  </div>
}
