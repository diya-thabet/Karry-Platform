// Dates and times of day as text, and as milliseconds written as if they were UTC.

/** The date of a local time written as if it were UTC, "YYYY-MM-DD". */
export const isoDate = (local: number) => new Date(local).toISOString().slice(0, 10);

/** The start of a date, as if it were UTC. */
export const dateAt = (date: string) => Date.parse(`${date}T00:00:00Z`);

/** The minutes from midnight of a time of day, "HH:MM". */
export const minutesOf = (time: string) => Number(time.slice(0, 2)) * 60 + Number(time.slice(3, 5));
