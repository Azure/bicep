// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { Memento, MessageItem, WorkspaceConfiguration } from "vscode";

import { mkdtemp, rm, writeFile } from "fs/promises";
import os from "os";
import path from "path";
import { daysToMs, monthsToDays, weeksToDays } from "../../../infrastructure/timing";
import { IPersistedSurveyState, ISharedSurveyState, ISurveyInfo, Survey } from "../surveys";

type SurveyResponse = MessageItem & { id: string };

describe("Survey", () => {
  function createEnabledConfiguration(options?: { clearState?: boolean }): Pick<WorkspaceConfiguration, "get"> {
    function get<T>(section: string): T | undefined;
    function get<T>(section: string, defaultValue: T): T;
    function get<T>(section: string, defaultValue?: T): T | undefined {
      if (section === "debug.surveys.clearState" && options?.clearState !== undefined) {
        return options.clearState as T;
      }

      return defaultValue;
    }

    return { get };
  }

  function createMemento(): Memento {
    const values = new Map<string, unknown>();

    function get<T>(key: string): T | undefined;
    function get<T>(key: string, defaultValue: T): T;
    function get<T>(key: string, defaultValue?: T): T | undefined {
      return values.has(key) ? (values.get(key) as T) : defaultValue;
    }

    return {
      keys: () => [...values.keys()],
      get,
      update: async (key: string, value: unknown): Promise<void> => {
        if (value === undefined) {
          values.delete(key);
        } else {
          values.set(key, value);
        }
      },
    };
  }

  function createMocks(options: {
    surveyInfo?: ISurveyInfo;
    isSurveyAvailable: boolean;
    initialSharedState?: ISharedSurveyState;
    clearState?: boolean;
    onPromptShown?: () => void;
    readSharedSurveyState?: () => Promise<ISharedSurveyState | undefined>;
    writeSharedSurveyState?: (state: ISharedSurveyState) => Promise<void>;
  }) {
    const globalStorage = createMemento();
    const surveyInfo =
      options.surveyInfo ??
      <ISurveyInfo>{
        akaLinkToSurvey: "link",
        postponeAfterTakenInDays: monthsToDays(1),
        postponeForLaterInDays: weeksToDays(1),
        surveyPrompt: "prompt",
        surveyStateKey: "testSurvey",
      };
    const configuration = createEnabledConfiguration({ clearState: options.clearState });
    let sharedState: ISharedSurveyState | undefined = options.initialSharedState
      ? { ...options.initialSharedState }
      : undefined;
    let sharedWriteCount = 0;
    let launchCount = 0;
    let nextResponse: SurveyResponse | undefined;
    let promptCount = 0;

    const survey = new Survey(globalStorage, surveyInfo, {
      showInformationMessage: async () => {
        promptCount++;
        options.onPromptShown?.();
        const response = nextResponse;
        nextResponse = undefined;
        return response;
      },
      getIsSurveyAvailable: async () => options.isSurveyAvailable,
      launchSurvey: async () => {
        launchCount++;
      },
      provideBicepConfiguration: () => configuration,
      readSharedSurveyState:
        options.readSharedSurveyState ?? (async () => (sharedState ? { ...sharedState } : undefined)),
      writeSharedSurveyState:
        options.writeSharedSurveyState ??
        (async (state) => {
          sharedWriteCount++;
          sharedState = { ...state };
        }),
    });

    return {
      globalStorage,
      get launchCount() {
        return launchCount;
      },
      get promptCount() {
        return promptCount;
      },
      get sharedState() {
        return sharedState;
      },
      get sharedWriteCount() {
        return sharedWriteCount;
      },
      resetPrompts: () => {
        nextResponse = undefined;
        promptCount = 0;
      },
      respondWith: (response: SurveyResponse | undefined) => {
        nextResponse = response;
      },
      setSharedState: (state: ISharedSurveyState | undefined) => {
        sharedState = state ? { ...state } : undefined;
      },
      survey,
    };
  }

  test("postpones for 180 days when the user chooses don't ask again", async () => {
    const mocks = createMocks({ isSurveyAvailable: true });
    const start = new Date();
    let now = start;

    // Show and respond with "Don't Ask Again"
    mocks.respondWith({
      title: "Don't Ask Again",
      id: "dontAskAgain",
    });
    await mocks.survey.checkShowSurvey(now);

    expect(mocks.promptCount).toBe(1);
    expect(mocks.globalStorage.get<IPersistedSurveyState>("testSurvey")?.postponedUntilMs).toBe(
      now.valueOf() + daysToMs(180),
    );

    // Try again at 179 days, should not show
    now = new Date(start.valueOf() + daysToMs(179));
    mocks.resetPrompts();
    await mocks.survey.checkShowSurvey(now);
    expect(mocks.promptCount).toBe(0);

    // Try again at 181 days, should show
    now = new Date(start.valueOf() + daysToMs(181));
    mocks.resetPrompts();
    await mocks.survey.checkShowSurvey(now);
    expect(mocks.promptCount).toBe(1);
  });

  test("doesn't prompt when the survey is unavailable", async () => {
    const mocks = createMocks({
      isSurveyAvailable: false,
    });

    // Try to show, should not ask
    await mocks.survey.checkShowSurvey(new Date());

    expect(mocks.promptCount).toBe(0);
  });

  test("prompts when an available survey hasn't been taken", async () => {
    const mocks = createMocks({
      isSurveyAvailable: true,
    });

    // Should show
    await mocks.survey.checkShowSurvey(new Date());

    expect(mocks.promptCount).toBe(1);
  });

  test("postpones after taking the survey", async () => {
    const postponeAfterYes = 100;
    const mocks = createMocks({
      isSurveyAvailable: true,
      surveyInfo: {
        akaLinkToSurvey: "link",
        postponeAfterTakenInDays: postponeAfterYes,
        postponeForLaterInDays: 1,
        surveyPrompt: "prompt",
        surveyStateKey: "testSurvey",
      },
    });
    const start = new Date();
    let now = start;

    // Show and respond with yes
    mocks.respondWith({
      title: "Jawohl",
      id: "yes",
    });
    await mocks.survey.checkShowSurvey(now);

    expect(mocks.promptCount).toBe(1);
    expect(mocks.globalStorage.get<IPersistedSurveyState>("testSurvey")?.postponedUntilMs).toBeUndefined();
    expect(mocks.globalStorage.get<IPersistedSurveyState>("testSurvey")?.lastTakenMs).toBe(now.valueOf());

    // Try again, right before the postponement date
    now = new Date(start.valueOf() + daysToMs(postponeAfterYes) - 1);
    mocks.resetPrompts();
    await mocks.survey.checkShowSurvey(now);

    // Shouldn't have asked
    expect(mocks.promptCount).toBe(0);

    // Try again, on the postponement date
    now = new Date(start.valueOf() + daysToMs(postponeAfterYes));
    mocks.resetPrompts();
    await mocks.survey.checkShowSurvey(now);

    expect(mocks.promptCount).toBe(1);

    // Try again, the day after the postponement date
    now = new Date(start.valueOf() + daysToMs(postponeAfterYes + 1));
    mocks.resetPrompts();
    await mocks.survey.checkShowSurvey(now);

    // Should have been shown
    expect(mocks.promptCount).toBe(1);
  });

  test("postpones when the user chooses later", async () => {
    const postponeLaterDays = 10;
    const mocks = createMocks({
      isSurveyAvailable: true,
      surveyInfo: {
        akaLinkToSurvey: "link",
        postponeAfterTakenInDays: postponeLaterDays * 2,
        postponeForLaterInDays: postponeLaterDays,
        surveyPrompt: "prompt",
        surveyStateKey: "testSurvey",
      },
    });
    const start = new Date();
    let now = start;

    // Ask and respond with "Remind Me Later"
    mocks.respondWith({
      title: "Remind Me Later",
      id: "later",
    });
    await mocks.survey.checkShowSurvey(now);

    expect(mocks.promptCount).toBe(1);
    expect(mocks.globalStorage.get<IPersistedSurveyState>("testSurvey")?.postponedUntilMs).toBe(
      now.valueOf() + daysToMs(postponeLaterDays),
    );

    // Try again, a day before the postponement date
    now = new Date(start.valueOf() + daysToMs(postponeLaterDays - 1));
    mocks.resetPrompts();
    await mocks.survey.checkShowSurvey(now);

    // Shouldn't have asked
    expect(mocks.promptCount).toBe(0);

    // Try again, a day after the postponement date
    now = new Date(start.valueOf() + daysToMs(postponeLaterDays + 1));
    mocks.resetPrompts();
    await mocks.survey.checkShowSurvey(now);

    // Should have asked
    expect(mocks.promptCount).toBe(1);
  });

  test("postpones when the user dismisses the prompt", async () => {
    const postponeLaterDays = 7;
    const mocks = createMocks({
      isSurveyAvailable: true,
      surveyInfo: {
        akaLinkToSurvey: "link",
        postponeAfterTakenInDays: postponeLaterDays * 2,
        postponeForLaterInDays: postponeLaterDays,
        surveyPrompt: "prompt",
        surveyStateKey: "testSurvey",
      },
    });
    const start = new Date();
    let now = start;

    // Show and dismiss
    mocks.respondWith(undefined);
    await mocks.survey.checkShowSurvey(now);

    expect(mocks.promptCount).toBe(1);
    // Should postpone same as "later"
    expect(mocks.globalStorage.get<IPersistedSurveyState>("testSurvey")?.postponedUntilMs).toBe(
      now.valueOf() + daysToMs(postponeLaterDays),
    );

    // Try again, a day before the postponement date
    now = new Date(start.valueOf() + daysToMs(postponeLaterDays - 1));
    mocks.resetPrompts();
    await mocks.survey.checkShowSurvey(now);

    // Shouldn't have asked
    expect(mocks.promptCount).toBe(0);

    // Try again, a day after the postponement date
    now = new Date(start.valueOf() + daysToMs(postponeLaterDays + 1));
    mocks.resetPrompts();
    await mocks.survey.checkShowSurvey(now);

    // Should have asked
    expect(mocks.promptCount).toBe(1);
  });

  test("recovers from corrupt persisted state", async () => {
    const mocks = createMocks({
      isSurveyAvailable: true,
    });

    // Should show in spite of corrupt state
    await mocks.globalStorage.update("testSurvey", {
      lastTakenMs: "whoops",
      postponedUntilMs: -1,
    });
    await mocks.survey.checkShowSurvey(new Date());

    expect(mocks.promptCount).toBe(1);
  });

  test.each([
    [301, true],
    [302, false],
    [200, false],
    [undefined, false],
  ] as const)("maps survey link status %s to availability %s", async (statusCode, expected) => {
    const actual = await Survey.getIsSurveyAvailable("https://example.test", async () => statusCode);

    expect(actual).toBe(expected);
  });

  test("returns false when checking survey availability fails", async () => {
    const actual = await Survey.getIsSurveyAvailable("https://example.test", async () => {
      throw new Error("Host not found");
    });

    expect(actual).toBe(false);
  });

  test("suppresses prompt when shared survey state has a future next_prompt_time", async () => {
    const now = new Date("2026-12-08T22:15:00.000Z");
    const futureNextPrompt = new Date(now.valueOf() + daysToMs(30)).toISOString();
    const mocks = createMocks({
      isSurveyAvailable: true,
      initialSharedState: {
        last_prompt_time: "2026-12-01T10:00:00Z",
        next_prompt_time: futureNextPrompt,
      },
    });

    await mocks.survey.checkShowSurvey(now);

    expect(mocks.promptCount).toBe(0);
    expect(mocks.sharedWriteCount).toBe(0);
  });

  test("ignores shared survey cooldown when debug.surveys.clearState is enabled", async () => {
    const now = new Date("2026-12-08T22:15:00.000Z");
    const mocks = createMocks({
      isSurveyAvailable: true,
      clearState: true,
      initialSharedState: {
        next_prompt_time: new Date(now.valueOf() + daysToMs(30)).toISOString(),
      },
    });

    await mocks.survey.checkShowSurvey(now);

    expect(mocks.promptCount).toBe(1);
  });

  test("prompts when shared survey state has a past next_prompt_time", async () => {
    const now = new Date("2026-12-08T22:15:00.000Z");
    const mocks = createMocks({
      isSurveyAvailable: true,
      initialSharedState: {
        last_prompt_time: "2026-06-01T10:00:00Z",
        next_prompt_time: "2026-12-01T10:00:00Z",
      },
    });

    mocks.respondWith({ title: "Remind Me Later", id: "later" });
    await mocks.survey.checkShowSurvey(now);

    expect(mocks.promptCount).toBe(1);
  });

  test.each([
    ["yes", 180],
    ["dontAskAgain", 180],
    ["later", 7],
  ] as const)(
    "updates shared survey state on %s response and preserves unknown keys",
    async (responseId, expectedCooldownDays) => {
      const now = new Date("2026-12-08T22:15:00.000Z");
      const mocks = createMocks({
        isSurveyAvailable: true,
        surveyInfo: {
          akaLinkToSurvey: "bicep-csat-survey",
          postponeAfterTakenInDays: monthsToDays(6),
          postponeForLaterInDays: 7,
          surveyPrompt: "prompt",
          surveyStateKey: "testSurvey",
        },
        initialSharedState: {
          next_prompt_time: "2026-11-01T00:00:00Z",
          extra_key: "preserved",
        },
      });

      mocks.respondWith({ title: responseId, id: responseId });
      await mocks.survey.checkShowSurvey(now);

      expect(mocks.promptCount).toBe(1);
      expect(mocks.sharedState).toEqual({
        extra_key: "preserved",
        last_prompt_time: now.toISOString(),
        next_prompt_time: new Date(now.valueOf() + daysToMs(expectedCooldownDays)).toISOString(),
      });
    },
  );

  test.each(["yes", "dontAskAgain", "later"] as const)(
    "does not shorten an already-longer next_prompt_time when responding with %s",
    async (responseId) => {
      const now = new Date("2026-12-08T22:15:00.000Z");
      const longerNextPrompt = new Date(now.valueOf() + daysToMs(365)).toISOString();
      const mocks = createMocks({
        isSurveyAvailable: true,
        surveyInfo: {
          akaLinkToSurvey: "bicep-csat-survey",
          postponeAfterTakenInDays: monthsToDays(6),
          postponeForLaterInDays: 7,
          surveyPrompt: "prompt",
          surveyStateKey: "testSurvey",
        },
        onPromptShown: () => {
          // Simulate CLI or PowerShell writing a longer cooldown while the VS Code prompt is open
          mocks.setSharedState({
            last_prompt_time: "2026-12-08T22:14:00Z",
            next_prompt_time: longerNextPrompt,
            source: "cli",
          });
        },
      });

      mocks.respondWith({ title: responseId, id: responseId });
      await mocks.survey.checkShowSurvey(now);

      expect(mocks.sharedState).toEqual({
        source: "cli",
        last_prompt_time: now.toISOString(),
        next_prompt_time: longerNextPrompt,
      });
    },
  );

  test("falls back gracefully when reading or writing shared survey state fails", async () => {
    const now = new Date("2026-12-08T22:15:00.000Z");
    const mocks = createMocks({
      isSurveyAvailable: true,
      readSharedSurveyState: async () => {
        throw new Error("EACCES: permission denied, open bicep_survey.json");
      },
      writeSharedSurveyState: async () => {
        throw new Error("EROFS: read-only file system");
      },
    });

    mocks.respondWith({ title: "Take Survey", id: "yes" });
    await expect(mocks.survey.checkShowSurvey(now)).resolves.toBeUndefined();

    expect(mocks.promptCount).toBe(1);
    expect(mocks.launchCount).toBe(1);
    expect(mocks.globalStorage.get<IPersistedSurveyState>("testSurvey")?.lastTakenMs).toBe(now.valueOf());
  });

  test("resolves shared survey state path from AZURE_CONFIG_DIR or ~/.azure", () => {
    const previousAzureConfigDir = process.env.AZURE_CONFIG_DIR;
    try {
      const customConfigDir = path.join(os.tmpdir(), "custom-azure-config");
      process.env.AZURE_CONFIG_DIR = customConfigDir;
      expect(Survey.getSharedSurveyStatePath()).toBe(path.join(customConfigDir, "bicep_survey.json"));

      delete process.env.AZURE_CONFIG_DIR;
      expect(Survey.getSharedSurveyStatePath()).toBe(path.join(os.homedir(), ".azure", "bicep_survey.json"));
    } finally {
      if (previousAzureConfigDir === undefined) {
        delete process.env.AZURE_CONFIG_DIR;
      } else {
        process.env.AZURE_CONFIG_DIR = previousAzureConfigDir;
      }
    }
  });

  test("reads and writes shared survey state file safely on disk", async () => {
    const tempDir = await mkdtemp(path.join(os.tmpdir(), "bicep-survey-test-"));
    try {
      const stateFilePath = path.join(tempDir, "nested", "bicep_survey.json");
      expect(await Survey.readSharedSurveyState(stateFilePath)).toBeUndefined();

      await Survey.writeSharedSurveyState(
        {
          last_prompt_time: "2026-12-08T22:15:00Z",
          next_prompt_time: "2027-06-06T22:15:00Z",
        },
        stateFilePath,
      );

      expect(await Survey.readSharedSurveyState(stateFilePath)).toEqual({
        last_prompt_time: "2026-12-08T22:15:00Z",
        next_prompt_time: "2027-06-06T22:15:00Z",
      });

      // Corrupt JSON returns undefined without throwing
      await writeFile(stateFilePath, "{not-valid-json", "utf8");
      expect(await Survey.readSharedSurveyState(stateFilePath)).toBeUndefined();

      // Writing under a file path (invalid parent directory) fails silently without throwing
      const invalidNestedPath = path.join(stateFilePath, "cannot-create", "bicep_survey.json");
      await expect(
        Survey.writeSharedSurveyState({ next_prompt_time: "2027-06-06T22:15:00Z" }, invalidNestedPath),
      ).resolves.toBeUndefined();
    } finally {
      await rm(tempDir, { recursive: true, force: true });
    }
  });
});
