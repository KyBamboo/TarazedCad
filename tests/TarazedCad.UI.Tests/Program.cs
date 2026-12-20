using TarazedCad.Testing;

// Tests of UI logic that needs no window or OpenGL context (geometry helpers, cache keys).
// They run on a fixed day out of the Christmas season, so that a run in December draws what one in July does (the
// view cube's default is the car, the Welcome dialog has no branches); the season's own tests set their days.
TarazedCad.UI.Screen.Season.TodayOverride = new DateTime(2026, 7, 1);
return TestRunner.Run(args);
