// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

export interface SourceGraphOperations<T> {
  fetchUpdate: () => Promise<T>;
  applyUpdate: (update: T) => void;
}

/** Serialize source mutations and coalesce document notifications. The graph owns layout work. */
export class SourceGraphCoordinator<T> {
  private pending = false;
  private mutating = false;
  private generation = 0;
  private mutationQueue: Promise<void> = Promise.resolve();
  private drain: Promise<void> | undefined;
  private idleWaiters: PromiseWithResolvers<void> | undefined;

  constructor(private operations?: SourceGraphOperations<T>) {}

  setOperations(operations: SourceGraphOperations<T>) {
    this.operations = operations;
  }

  invalidateUpdate() {
    this.generation++;
  }

  requestUpdate(): Promise<void> {
    this.invalidateUpdate();
    this.pending = true;
    return this.flush();
  }

  whenIdle(): Promise<void> {
    if (!this.drain && !this.mutating) return Promise.resolve();
    this.idleWaiters ??= Promise.withResolvers<void>();
    return this.idleWaiters.promise;
  }

  runMutation(mutate: () => Promise<void>): Promise<void> {
    const run = async () => {
      this.invalidateUpdate();
      this.mutating = true;
      try {
        await mutate();
      } finally {
        this.mutating = false;
        await this.requestUpdate();
      }
    };
    this.mutationQueue = this.mutationQueue.then(run, run);
    return this.mutationQueue;
  }

  private flush(): Promise<void> {
    if (this.mutating || this.drain) return this.whenIdle();
    this.drain = this.refresh();
    return this.drain.finally(() => {
      this.drain = undefined;
      if (this.mutating) return;
      // A notification can arrive between the last pass and this microtask.
      if (this.pending) return this.flush();
      this.idleWaiters?.resolve();
      this.idleWaiters = undefined;
    });
  }

  private async refresh() {
    while (this.pending && !this.mutating) {
      if (!this.operations) throw new Error("Graph update operations not initialized.");
      this.pending = false;
      const generation = this.generation;
      const update = await this.operations.fetchUpdate();
      // Never publish an edit before its node ID has been bound to the drop position.
      if (this.mutating || generation !== this.generation) {
        this.pending = true;
        continue;
      }
      this.operations.applyUpdate(update);
    }
  }
}
