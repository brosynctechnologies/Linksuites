/**
 * The ten pictures of a pupil's sign-in code on a class device. A code is four of them in order; the API stores each as its number
 * (0 to 9), so the same code can be shown as pictures or as digits.
 */
export const PICTURES: { emoji: string; name: string }[] = [
  { emoji: "🐱", name: "cat" },
  { emoji: "🐶", name: "dog" },
  { emoji: "☀️", name: "sun" },
  { emoji: "⚽", name: "ball" },
  { emoji: "🐟", name: "fish" },
  { emoji: "🚗", name: "car" },
  { emoji: "🌳", name: "tree" },
  { emoji: "⭐", name: "star" },
  { emoji: "🍎", name: "apple" },
  { emoji: "🏠", name: "house" },
];

export const CODE_LENGTH = 4;

/** "cat, sun, sun, fish" */
export function codeWords(code: number[]): string {
  return code.map((n) => PICTURES[n]?.name ?? String(n)).join(", ");
}
