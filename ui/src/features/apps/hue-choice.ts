/**
 * The colors the dialogs offer, and the one they offer first.
 *
 * The dashboard never copies the server's hue function here: a card's default color comes from the api
 * (`AppCatalog.IconHue`), and a dialog only ever paints a color it was given by the api or chose here.
 * What is decided here is which color to *suggest* for a card that does not exist yet — the offered
 * choices are a fixed ring, and the suggestion is the one farthest from every color already in the
 * grid, so a new card cannot read as one of its neighbours.
 */

/** Degrees between two choices: 24 swatches around the 360-degree wheel. */
export const HueStep = 15;

/** The choices themselves, as hue degrees, in wheel order. */
export const HueChoices: readonly number[] = Array.from(
  { length: 360 / HueStep },
  (_, index) => index * HueStep,
);

/** How far apart two hues are on the wheel, so 350° and 10° are 20° apart, not 340°. */
export const hueDistance = (a: number, b: number): number => {
  const difference = Math.abs(a - b) % 360;
  return Math.min(difference, 360 - difference);
};

/**
 * The choice farthest from every color already shown, ties to the lower one: a new card lands where
 * the grid has room rather than next to the card it looks like. With nothing in the grid any color is
 * equally far, and the first one wins.
 */
export const farthestHue = (taken: readonly number[]): number => {
  const used = taken.filter((hue) => Number.isFinite(hue));

  return HueChoices.reduce(
    (best, candidate) => {
      const distance = Math.min(
        ...used.map((hue) => hueDistance(candidate, hue)),
      );
      return distance > best.distance ? { hue: candidate, distance } : best;
    },
    { hue: HueChoices[0], distance: -1 },
  ).hue;
};
