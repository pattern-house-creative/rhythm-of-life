import Toybox.Application;
import Toybox.Background;
import Toybox.Lang;
import Toybox.System;
import Toybox.Time;
import Toybox.WatchUi;

(:glance, :background)
class RhythmWidget extends Application.AppBase {
    function initialize() { AppBase.initialize(); }

    function getGlanceView() as [WatchUi.GlanceView] or [WatchUi.GlanceView, WatchUi.GlanceViewDelegate] or Null { return [new SummaryGlance()]; }
    function getInitialView() as [WatchUi.Views] or [WatchUi.Views, WatchUi.InputDelegates] {
        schedule();
        return [new SummaryDetail()];
    }
    private function schedule() as Void {
        if (RhythmRelay.configured()) { Background.registerForTemporalEvent(new Time.Duration(WristFeature.REFRESH_SECONDS)); }
        else if (Background.getTemporalEventRegisteredTime() != null) { Background.deleteTemporalEvent(); }
    }
    function onSettingsChanged() as Void {
        var g = Application.Storage.getValue("generation");
        Application.Storage.setValue("generation", g instanceof Number ? g + 1 : 1);
        Application.Storage.deleteValue("summary");
        Application.Storage.deleteValue("lastAttempt");
        schedule();
        WatchUi.requestUpdate();
    }
    function onBackgroundData(data as PersistableType) as Void { WatchUi.requestUpdate(); }
    function getServiceDelegate() as [System.ServiceDelegate] { return [new SummaryService()]; }
}

(:background)
class SummaryService extends System.ServiceDelegate {
    var request;
    function initialize() { ServiceDelegate.initialize(); }
    function onTemporalEvent() as Void {
        request = new SummaryRequest(method(:finished));
        request.start();
    }
    function finished() as Void { request = null; Background.exit(true); }
}

(:background)
class SummaryRequest {
    private var _finished as Method;
    private var _generation;
    private var _sequence;
    function initialize(finished as Method) { _finished = finished; }
    function start() as Void {
        startIfDue(RhythmRelay.configured(),System.getDeviceSettings().phoneConnected,Time.now().value());
    }
    function startIfDue(configured as Boolean, connected as Boolean, now as Number) as Void {
        _generation = Application.Storage.getValue("generation");
        var last = Application.Storage.getValue("lastAttempt");
        var old = Application.Storage.getValue("summary");
        if (configured && connected && WristFeature.MIN_REQUEST_SECONDS > 0 &&
                last instanceof Number && now >= last) {
            var retry = old instanceof Dictionary && old["offline"] == true;
            var delay = retry ? 30 : WristFeature.MIN_REQUEST_SECONDS;
            if (now - last < delay) { _finished.invoke(); return; }
        }
        var previous = Application.Storage.getValue("requestSequence");
        _sequence = previous instanceof Number ? previous + 1 : 1;
        Application.Storage.setValue("requestSequence", _sequence);
        if (!configured) { received(401, null); return; }
        if (!connected && WristFeature.MIN_REQUEST_SECONDS > 0) { received(-1, null); return; }
        if (WristFeature.MIN_REQUEST_SECONDS > 0) { Application.Storage.setValue("lastAttempt", now); }
        try { RhythmRelay.fetchPath(WristFeature.PATH, method(:received)); }
        catch (e) { received(-1, null); }
    }
    function received(code as Number, data as Dictionary or String or Null) as Void {
        if (_generation == Application.Storage.getValue("generation") &&
                _sequence == Application.Storage.getValue("requestSequence")) {
            var old = Application.Storage.getValue("summary");
            var next = SummaryCache.receive(old instanceof Dictionary ? old : null, code, data, Time.now().value());
            Application.Storage.setValue("summary", next);
        }
        _finished.invoke();
    }
}
