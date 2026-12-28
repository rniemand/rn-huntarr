/** "2026-12" as "December 2026". */
export const monthName = (month: string) => new Date(`${month}-01T00:00`).toLocaleDateString(undefined, { month: 'long', year: 'numeric' });
/** A year and a month of it, January 0, as "2026-01". */
export const monthOf = (year: number, month: number) => `${year}-${String(month + 1).padStart(2, '0')}`;
