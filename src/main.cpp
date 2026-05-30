#include <Arduino.h>

constexpr byte ENCODER_CLK_PIN = 2;
constexpr byte ENCODER_DT_PIN = 3;
constexpr byte ENCODER_SW_PIN = 4;
constexpr long SERIAL_BAUD = 250000;
constexpr unsigned long BUTTON_DEBOUNCE_MS = 40;
constexpr char LEFT_KEY = 'O';
constexpr char RIGHT_KEY = 'P';
constexpr bool INVERT_DIRECTION = false;

volatile long encoderPosition = 0;
volatile int pendingDelta = 0;
volatile byte lastEncodedState = 0;

int lastButtonState = HIGH;
unsigned long lastButtonChangeMs = 0;

void updateEncoder() {
  const byte clk = digitalRead(ENCODER_CLK_PIN);
  const byte dt = digitalRead(ENCODER_DT_PIN);
  const byte encodedState = (clk << 1) | dt;
  const byte transition = (lastEncodedState << 2) | encodedState;

  if (transition == 0b1101 || transition == 0b0100 ||
      transition == 0b0010 || transition == 0b1011) {
    encoderPosition++;
    pendingDelta++;
  } else if (transition == 0b1110 || transition == 0b0111 ||
             transition == 0b0001 || transition == 0b1000) {
    encoderPosition--;
    pendingDelta--;
  }

  lastEncodedState = encodedState;
}

void readEncoderChange(long &position, int &delta) {
  noInterrupts();
  position = encoderPosition;
  delta = pendingDelta;
  pendingDelta = 0;
  interrupts();
}

void resetEncoder() {
  noInterrupts();
  encoderPosition = 0;
  pendingDelta = 0;
  interrupts();
}

void setup() {
  pinMode(ENCODER_CLK_PIN, INPUT_PULLUP);
  pinMode(ENCODER_DT_PIN, INPUT_PULLUP);
  pinMode(ENCODER_SW_PIN, INPUT_PULLUP);

  Serial.begin(SERIAL_BAUD);
  while (!Serial) {
  }

  lastEncodedState = (digitalRead(ENCODER_CLK_PIN) << 1) |
                     digitalRead(ENCODER_DT_PIN);

  attachInterrupt(digitalPinToInterrupt(ENCODER_CLK_PIN), updateEncoder, CHANGE);
  attachInterrupt(digitalPinToInterrupt(ENCODER_DT_PIN), updateEncoder, CHANGE);

  delay(100);
}

void loop() {
  long position = 0;
  int delta = 0;

  readEncoderChange(position, delta);

  if (delta != 0) {
    if (INVERT_DIRECTION) {
      delta = -delta;
    }

    const char keyToSend = delta < 0 ? LEFT_KEY : RIGHT_KEY;
    const int pressCount = abs(delta);

    for (int press = 0; press < pressCount; press++) {
      Serial.write(keyToSend);
    }
  }

  const int buttonState = digitalRead(ENCODER_SW_PIN);
  const unsigned long now = millis();

  if (buttonState != lastButtonState && now - lastButtonChangeMs >= BUTTON_DEBOUNCE_MS) {
    lastButtonChangeMs = now;
    lastButtonState = buttonState;

    if (buttonState == LOW) {
      resetEncoder();
    }
  }
}
