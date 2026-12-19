// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { GraphProjection } from "../graph-projection";
import type { GraphProps } from "../types";

import { useLayoutEffect, useState } from "react";
import { graphCommittedAtom, intrinsicSizeRevisionAtom } from "../atoms";
import { useGraphStore } from "../context/graph-store";
import { useFitViewToBounds } from "../hooks/use-fit-view";
import { commandsAtom, useViewportCenter } from "../hooks/use-graph";
import { LayoutSession } from "./layout-session";

/** React reports measurement boundaries. A session owns the lifetime of the work across renders. */
export function useGraphLayout<T>(projection: GraphProjection<T>, props: GraphProps<T>) {
  const store = useGraphStore();
  const viewportCenter = useViewportCenter();
  const fit = useFitViewToBounds();
  const [session] = useState(() => new LayoutSession<T>(store, viewportCenter, fit, props));

  useLayoutEffect(() => {
    session.configure(props);
  });
  useLayoutEffect(() => {
    if (store.get(commandsAtom)) throw new Error("A GraphProvider can only host one Graph.");
    store.set(commandsAtom, session);
    const measure = () => {
      if (store.get(graphCommittedAtom)) session.measure();
    };
    const unsubscribeCommit = store.sub(graphCommittedAtom, measure);
    const unsubscribeSize = store.sub(intrinsicSizeRevisionAtom, measure);
    return () => {
      unsubscribeCommit();
      unsubscribeSize();
      session.cancel();
      store.set(commandsAtom, null);
    };
  }, [session, store]);

  useLayoutEffect(() => session.present(projection), [projection, session]);
  return session;
}
