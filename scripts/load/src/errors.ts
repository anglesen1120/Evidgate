/** A refusal the operator can fix (arguments, fixture, token variable): nothing was sent. */
export class Refusal extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'Refusal';
  }
}
