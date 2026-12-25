// A container runtime for the specs that keeps every argument list it was given and answers from a
// function the spec supplies, so no spec needs a container engine.
import type { CommandOptions, CommandResult, ContainerRuntime } from './types.js';

export interface RecordingRuntime extends ContainerRuntime {
  /** Every argument list, in the order the code under test sent them. */
  readonly calls: (readonly string[])[];
  /** The options given with each call, at the same index as `calls`. */
  readonly options: (CommandOptions | undefined)[];
}

export type Answer = (args: readonly string[], index: number) => CommandResult;

const succeeded: Answer = () => ({ code: 0, stdout: '' });

export function createRecordingRuntime(answer: Answer = succeeded): RecordingRuntime {
  const calls: (readonly string[])[] = [];
  const options: (CommandOptions | undefined)[] = [];
  return {
    name: 'docker',
    calls,
    options,
    run(args, commandOptions) {
      const index = calls.length;
      calls.push([...args]);
      options.push(commandOptions);
      return Promise.resolve(answer(args, index));
    },
  };
}
