// USERS-44: the colours and pictures an account can have. The server keeps their names. White text reads on every colour (4.5 or more).
export const colours: Record<string, string> = { blue: '#1a63c2', teal: '#00707a', green: '#1b7a3d', orange: '#a04a00', red: '#b3261e', pink: '#b0246b', purple: '#7b3fc4', grey: '#5b6470' };
export const pictures: Record<string, string> = { cat: '🐱', dog: '🐶', fox: '🦊', bear: '🐻', panda: '🐼', lion: '🦁', frog: '🐸', owl: '🦉', penguin: '🐧', unicorn: '🦄', dragon: '🐲', octopus: '🐙',
  rocket: '🚀', robot: '🤖', ghost: '👻', star: '⭐', heart: '💜', flower: '🌻', pizza: '🍕', football: '⚽', guitar: '🎸', headphones: '🎧', popcorn: '🍿', game: '🎮' };

/** What to show for an account; without a choice its first letter, in a colour that is always the same for that name. */
export function look(name: string, chosen?: { colour: string; icon: string }): { colour: string; text: string } {
  const names = Object.keys(colours);
  const own = [...name].reduce((n, c) => (n * 31 + c.codePointAt(0)!) % 9973, 7) % names.length;
  return { colour: colours[chosen?.colour ?? ''] ?? colours[names[own]], text: pictures[chosen?.icon ?? ''] ?? [...name][0]?.toUpperCase() ?? '?' };
}
