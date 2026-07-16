extends Node

# Personal iOS smoke tests run without the proprietary FMOD iOS SDK. The
# managed audio facade is backed by the no-op proxy below, so this autoload only
# needs to keep the project setting valid during startup.
