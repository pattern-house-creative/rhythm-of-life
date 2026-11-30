import Toybox.Application;
import Toybox.Background;
import Toybox.System;
import Toybox.Time;
import Toybox.Lang;
import Toybox.WatchUi;

(:background)
class RhythmSkyApp extends Application.AppBase {
    private var _view as RhythmSkyView?;

    function initialize() {
        AppBase.initialize();
    }

    function getInitialView() as [WatchUi.Views] or [WatchUi.Views, WatchUi.InputDelegates] {
        scheduleRelay();
        var view = new RhythmSkyView();
        _view = view;
        return [view];
    }

    (:live)
    private function scheduleRelay() as Void {
        if (RhythmRelay.configured() && Application.Properties.getValue("glucose") != false) {
            Background.registerForTemporalEvent(new Time.Duration(300));
        } else if (Background.getTemporalEventRegisteredTime() != null) {
            Background.deleteTemporalEvent();
        }
    }

    (:sample)
    private function scheduleRelay() as Void {}

    function getServiceDelegate() as [System.ServiceDelegate] {
        return [new GlucoseService()];
    }

    function onBackgroundData(data as PersistableType) as Void {
        if (_view != null) { _view.loadGlucose(); WatchUi.requestUpdate(); }
    }

    function onSettingsChanged() as Void {
        var generation = Application.Storage.getValue("relayGeneration");
        Application.Storage.setValue("relayGeneration", generation instanceof Number ? generation + 1 : 1);
        Application.Storage.deleteValue(Glucose.STORAGE_KEY);
        scheduleRelay();
        var view = _view;
        if (view != null) {
            view.loadSettings();
            view.loadGlucose();
            WatchUi.requestUpdate();
        }
    }
}
