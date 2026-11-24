import { TaskEvent, describeEvent } from './work-api';

function event(partial: Partial<TaskEvent>): TaskEvent {
  return {
    id: 'e',
    kind: 'Created',
    actorUserId: null,
    actorName: null,
    atUtc: '2026-11-13T09:00:00Z',
    oldValue: null,
    newValue: null,
    comment: null,
    hours: null,
    ...partial,
  };
}

describe('describeEvent', () => {
  const names = new Map([['u1', 'Ayşe']]);

  it('translates status and priority values', () => {
    expect(describeEvent(event({ kind: 'StatusChanged', oldValue: 'Todo', newValue: 'Done' }), names)).toBe(
      'Durumu değiştirdi: Yapılacak → Tamamlandı',
    );
    expect(describeEvent(event({ kind: 'PriorityChanged', oldValue: 'Medium', newValue: 'Urgent' }), names)).toBe(
      'Önceliği değiştirdi: Orta → Acil',
    );
  });

  it('resolves assignees by id and handles removed members and unassignment', () => {
    expect(describeEvent(event({ kind: 'Assigned', newValue: 'u1' }), names)).toBe('Atamayı değiştirdi: Ayşe');
    expect(describeEvent(event({ kind: 'Assigned', newValue: 'gone' }), names)).toBe('Atamayı değiştirdi: eski bir üye');
    expect(describeEvent(event({ kind: 'Assigned', newValue: null }), names)).toBe('Atamayı değiştirdi: kimse');
  });

  it('formats due dates and time entries', () => {
    expect(describeEvent(event({ kind: 'DueDateChanged', oldValue: null, newValue: '2026-11-20' }), names)).toBe(
      'Son tarihi değiştirdi: yok → 20.11.2026',
    );
    expect(describeEvent(event({ kind: 'TimeLogged', hours: 1.5, comment: 'Kurulum' }), names)).toBe('1.5 saat çalışma kaydetti: Kurulum');
  });
});
