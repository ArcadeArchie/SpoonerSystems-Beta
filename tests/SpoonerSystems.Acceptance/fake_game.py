"""Replay invented frames using the game's shipped wire schema on loopback."""

from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys
import time

import grpc
from google.protobuf import descriptor_pb2, descriptor_pool, message_factory


def load_schema(schema):
    files = descriptor_pb2.FileDescriptorSet.FromString(schema.read_bytes()).file
    pool = descriptor_pool.DescriptorPool()
    for name in ("types", "api"):
        pool.Add(next(f for f in files if f.name == f"sc/game/telemetry/v1/{name}.proto"))
    return pool


pool = load_schema(Path(sys.argv[1]))


def message(name):
    return message_factory.GetMessageClass(pool.FindMessageTypeByName("sc.game.telemetry.v1." + name))


def authorize(context):
    if Path("require-auth").exists() and dict(context.invocation_metadata()).get("authorization") != "Bearer sample-test-token":
        context.abort(grpc.StatusCode.UNAUTHENTICATED, "Test game requires authorization")


def actions(request, context):
    authorize(context)
    result = message("ListTriggerableActionsResponse")()
    result.actions.add(action_name="v_lights", category="ship", holdable=True)
    result.actions.add(action_name="v_power_toggle")
    result.actions.add(action_name="v_self_destruct")
    return result.SerializeToString()


def trigger(raw, context):
    authorize(context)
    request = message("TriggerGameActionRequest").FromString(raw)
    result = message("TriggerGameActionResponse")(status="TRIGGER_GAME_ACTION_STATUS_OK",
        message=f"{request.action_name}/{request.hold_ms}")
    return result.SerializeToString()


def stream(request, context):
    authorize(context)
    frame = message("TelemetryStreamResponse")()
    frame.actor.state.player_name = "Test Pilot"
    frame.actor.state.locomotion = "ACTOR_LOCOMOTION_STATE_SEATED"
    frame.actor.state.uec_balance = 1234567
    frame.actor.state.location.hierarchy.add(id="moon", display_name="Daymar")
    frame.actor.vitals.health.current = 75
    frame.actor.vitals.health.max = 100
    frame.vehicle.state.name = "Test Ship"
    frame.vehicle.state.class_name = "TEST_Ship"
    frame.vehicle.state.health = 0.875
    frame.game.state = "GAME_STATE_IN_GAME"
    frame.game.debug.fps = 62.5
    frame.game.debug.shard_name = "Local-001"
    frame.weapons.preset_name = "Group A"
    # Keep the connection live without depending on the client's polling interval.
    while context.is_active():
        if Path("track").exists():
            contract = frame.actor.state.tracked_contract
            contract.revision = 8 if Path("new-revision").exists() else 7
            if Path("revision-only").exists():
                contract.ClearField("details")
                frame.actor.state.player_name = "Sparse frame"
            else:
                contract.details.contract_id = "fixture"
                contract.details.title = "Courier"
                contract.details.current_objective.text = "Deliver" if Path("deliver").exists() else "Collect"
        if Path("flight").exists():
            state = frame.vehicle.state
            flight = state.flight
            flight.state.is_landed = not Path("takeoff").exists()
            flight.instruments.altitude = 100 if flight.state.is_landed else 145
            flight.instruments.radar_altitude = 5 if flight.state.is_landed else 145
            if Path("radar").exists():
                flight.instruments.radar_altitude = 25
            if Path("lost").exists():
                flight.instruments.altitude = 3.4e38
                flight.instruments.radar_altitude = 3.4e38
                flight.instruments.vertical_speed_indicator = 10
            flight.instruments.heading = 90
            flight.instruments.speed = 42
            if Path("parked").exists():
                flight.instruments.speed = 0
                flight.instruments.altitude = 0
                if not flight.state.is_landed:
                    flight.instruments.radar_altitude = 90 + frame.header.sequence * 0.6 if not Path("return").exists() else 1
                    flight.instruments.vertical_speed_indicator = 6
            if Path("jump").exists():
                active = not Path("arrive").exists()
                state.quantum_travel.state = "QUANTUM_TRAVEL_STATE_TRAVELING" if active else "QUANTUM_TRAVEL_STATE_IDLE"
                state.quantum_travel.destination.display_name = "Daymar"
                state.quantum_travel.remaining_distance_m = 10000000 - frame.header.sequence * 1000
                state.annunciators.misl = "ANNUNCIATOR_STATE_MAJOR_FLASHING"
            if Path("new-ship").exists():
                state.class_name = "TEST_Other"
        frame.header.sequence += 1
        yield frame.SerializeToString()
        time.sleep(0.1)


server = grpc.server(ThreadPoolExecutor(max_workers=2))
server.add_generic_rpc_handlers((grpc.method_handlers_generic_handler(
    "sc.game.telemetry.v1.GameTelemetryService",
    {"TelemetryStream": grpc.unary_stream_rpc_method_handler(stream),
     "ListTriggerableActions": grpc.unary_unary_rpc_method_handler(actions),
     "TriggerGameAction": grpc.unary_unary_rpc_method_handler(trigger)}),))
port = server.add_insecure_port("127.0.0.1:0")
server.start()
print(f"READY {port}", flush=True)
sys.stdin.buffer.read(1)
server.stop(0).wait()
